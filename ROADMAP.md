# Roadmap

Version 1.0 is a demo for a talk about Dapr: the messaging, the outbox, the failure handling and the security around a model that is not there. `rules-v0` is four fixed rules, and the README says so.

Version 2.0 puts a trained model in its place, end to end. Public data goes through the system, the system computes the features, a model is trained and tracked in MLflow, the worker serves it from the registry, and labels flow back for the next training. Dapr stays, as the infrastructure rather than the subject.

Even then it is a model trained on public, mostly simulated data, not a fraud detection product. Using it on real payments would need real data, its own validation and a legal review.

## Principles

- **One implementation of the features.** The API computes the `TransactionContext` when a transaction is registered, and training reads those stored snapshots. There is no second implementation in a notebook to drift away from the first.
- **Point in time.** Every feature, profile and label used for a transaction is one that was known before it. The context already works this way (half-open windows, never recalculated); profiles and labels must too.
- **Time-based evaluation.** Train on earlier months, test on later ones. A random split lets the model learn from the future.
- **Traceable predictions.** Each analysis records the model version and the feature schema version, and the model version leads to the run and the dataset it was trained on.
- **No data in the repository.** Datasets are downloaded with the user's own Kaggle token into a git-ignored folder and identified by checksum. CI never downloads them.
- **`rules-v0` stays.** It is the baseline every model must beat, and the fallback.

## 2.0: a trained model end to end

The steps are in the order of their dependencies. Each ends with something that works and is tested.

### 1. Dataset and import

Dataset: [Credit Card Transactions Fraud Detection](https://www.kaggle.com/datasets/kartik2112/fraud-detection), simulated with Sparkov. It has what the context needs: an account, a merchant, a time and an amount.

| Dataset column | AnomalyGuard |
|---|---|
| `cc_num` | account |
| `trans_num` | `externalTransactionId` |
| `trans_date_trans_time` | `occurredAt` (no time zone in the data: read as UTC) |
| `amt` | `amount`, currency USD |
| `merchant`, `category` | `merchantId`, `merchantCategory` |
| `lat`, `long`, `merch_lat`, `merch_long` | locations (step 3) |
| `is_fraud` | label (step 7) |

Not chosen: ULB Credit Card Fraud (real, but its features are PCA components without an account or a merchant, so the context cannot be computed); IEEE-CIS (the competition rules limit its use); PaySim (simulated transfers: see Open questions).

- A script downloads the files with the Kaggle API into `data/` (git-ignored), checks their checksums and records the dataset's version. Its licence is checked and named in the README before anything is published.
- The import is a command of the API that reuses `TransactionContext.Calculate`, so its snapshots are the same as those of a transaction registered over HTTP. It writes in batches: the dataset has over a million rows.
- Transactions are imported in the order they occurred. A transaction arriving late does not update contexts already stored, so any other order gives wrong contexts.
- Columns with personal data (names, address, date of birth, job) are dropped at import, simulated or not.
- The import does not enqueue analyses: the imported history is training data, and scoring it online would flood the worker with requests nobody waits for.

**Done when:** the whole dataset is imported in one tenant, the transaction count matches the files, every transaction has a context, and the time the import takes is measured and noted.

### 2. Behavioral profiles from history

Today profiles exist only as demo data (`DevelopmentDatabaseInitializer`).

- A job computes a new profile version per account from its transactions (median amount, average daily transactions).
- An account with no transactions in the period a profile covers gets no profile, not one with median 0: any amount would exceed limits that are multiples of 0.
- For imported history, a profile version is computed as of each day, from earlier transactions only. Training joins each transaction with the version valid at its time; `Analysis:ProfileFreshnessLimit` (30 days) still decides when a profile is too old.

**Done when:** profiles no longer come from the demo seed, and computing them again gives the same versions.

### 3. Feature schema 2

`TransactionContext` gets `CurrentSchemaVersion = 2`, and the message to the worker a new version (`transaction.analysis-requested.v2`), with examples in `tests/contracts`. New features:

- merchant category: already stored on the transaction (`MerchantCategory`), not yet a feature;
- amount relative to the account's history (ratio to the median, deviation);
- hour of day, and how usual it is for the account;
- distance between the account's home and the merchant, and from the previous transaction's merchant. This needs optional locations on the account and the transaction, which have none today;
- age of the account: time since its first transaction;
- amount spent today relative to the account's usual daily amount.

Messages of version 1 are still served by `rules-v0` until none is pending.

**Done when:** contexts of version 2 exist for the imported data, and both test suites read the new contract examples.

### 4. Training

A Python project of its own, `training/` (uv), apart from the worker, which only loads models.

- Reads contexts, profiles and labels from PostgreSQL through a read-only role.
- Splits by time: training, validation, and the last period held out as the test set.
- Evaluates `rules-v0` on the same test set, as the baseline.
- Trains LightGBM with class weights for the imbalance, and calibrates the score so that it is a probability (today it is a count of rules).
- Metrics: PR-AUC, and recall and precision at a fixed alert budget (the share of transactions flagged). The threshold is chosen on the validation set and stored with the model. Not accuracy: with fraud under 1% of transactions, flagging nothing scores over 99%.
- Reproducible: fixed seed, locked dependencies, dataset checksum.

**Done when:** one command trains a model, compares it with `rules-v0`, and logs the run to MLflow.

### 5. MLflow

- New Compose services: the MLflow server, a database of its own as the backend store, and MinIO for the artifacts.
- Logged with each run: parameters, metrics, the dataset (`mlflow.log_input`), the feature schema version as a tag, the model's signature, its threshold and a SHAP summary.
- Registry: the model `anomaly-guard`, with the aliases `champion` and `challenger` (MLflow's stages are deprecated).
- Promotion: a script compares the challenger with the champion on the newest held-out period. A person moves the alias; nothing is promoted automatically.

**Done when:** a training run registers a model version, and promoting it changes the model new transactions are scored with (step 6).

### 6. Serving

- The API chooses the model when a transaction is registered; today that is `Analysis:ModelVersion` in `appsettings.json`. In 2.0 the active version comes from the Dapr Configuration API and is set on promotion, so switching models needs no redeploy.
- The worker loads models from the registry, their artifacts from MinIO, at startup. A request names its model version, so the worker keeps every version that pending requests may name and loads an unknown one on first use. Today it rejects every version but `rules-v0`; in 2.0 only a version missing from the registry is rejected, and goes to the dead-letter topic as now.
- A champion that cannot be loaded at startup stops the worker, as invalid settings do now.
- `reasons` comes from the largest SHAP contributions, in words rather than feature names.
- The preview serves the same models. Its latency with a model is measured and noted in the README.

**Done when:** the end-to-end test trains a small model on fixture data, registers and promotes it, and a new transaction gets an analysis with that model version.

### 7. Labels

- `POST /transactions/{id}/labels`: fraud or legitimate, its source (dataset, chargeback, analyst) and when it became known. Append-only: a later verdict does not overwrite an earlier one.
- The dataset's `is_fraud` goes through the same table, with source `dataset`. As the time it became known it gets an assumed delay after the transaction (a setting), since real labels arrive weeks later.
- Training takes only labels known before its cutoff.

**Done when:** training reads labels only from this table, and a label posted through the API is in the next training run's data.

### 8. Documentation

- README: the status table, the "simulation" sentence (now: trained on public simulated data), and how to download the data, train and promote a model.
- Design notes for the new decisions: features from the system, the time-based split, pinned model versions, labels known only later.

## Later

### 2.1: shadow mode and monitoring

- The challenger scores every request alongside the champion. Its result is stored, not used.
- Drift: feature and score distributions against the training data (e.g. PSI), with Evidently or Prometheus and Grafana.
- Model quality over time, as labels arrive.
- Scheduled retraining with the same promotion gate. Promotion stays manual.

### 3.0: decisions

- A synchronous decision before authorization: rules and model give approve, review or block, within a latency budget. The Service Invocation path, today's preview, becomes the main one; Pub/Sub stays for analysis after the fact.
- Case management: transactions sent to review form a queue for analysts. Alert, review and verdict run as a Dapr Workflow, and the verdict becomes a label.

### Production hardening

- OIDC with the tenant as a claim in the token instead of the `X-Tenant-Id` header (Keycloak in Compose), and row-level security per tenant in PostgreSQL.
- Secrets from a Dapr secret store instead of the shared token in `compose.yaml`.
- Kubernetes with Helm. Sentry then checks each pod's service account, which closes the self-hosted limitation of any app id getting a certificate. KEDA scales the worker on stream lag.
- `GET /transactions`: the calling tenant's own transactions, page by page, also for a suspended tenant. Today a transaction can only be read by its id.
- Metrics, dashboards, SLOs and alerts; load tests (k6).
- The other known limitations: amounts in several currencies (converted, or statistics per currency), late transactions updating the contexts after them, reprocessing dead letters, sending requests again that never got a result, and moving to Kafka (for Dapr a change of component; Kafka's retention also allows replays).

## Non-goals

- A fraud detection product.
- Real cardholder data, in the repository or in CI.
- Deep learning for its own sake: gradient boosting on tabular features is the baseline to beat.

## Open questions

- Should the imported history also be scored online, as a load test of the whole path, or only offline?
- PaySim as a second dataset: transfers between accounts need a payee, which a transaction here does not have.
- Orchestrating training: a script and a scheduled job are enough for 2.0. Prefect or Airflow only once they are not.
