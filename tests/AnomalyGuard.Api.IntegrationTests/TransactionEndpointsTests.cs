using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnomalyGuard.Api.IntegrationTests;

public sealed class TransactionEndpointsTests(AnomalyGuardApiFactory factory) : IClassFixture<AnomalyGuardApiFactory>
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    private static object Request(
        Guid accountId,
        DateTimeOffset occurredAt,
        string? externalId = null,
        decimal amount = 100m,
        string currency = "PLN",
        string merchantId = "merchant-1") => new
        {
            accountId,
            externalTransactionId = externalId ?? Guid.NewGuid().ToString(),
            amount,
            currency,
            merchantId,
            merchantCategory = "electronics",
            occurredAt
        };

    private static StringContent RequestWithRawAmount(Guid accountId, string amountJson) => new(
        $$"""
        {
            "accountId": "{{accountId}}",
            "externalTransactionId": "{{Guid.NewGuid()}}",
            "amount": {{amountJson}},
            "currency": "PLN",
            "merchantId": "merchant-1",
            "occurredAt": "{{Noon:O}}"
        }
        """, Encoding.UTF8, "application/json");

    private static async Task<Guid> PostOkAsync(HttpClient client, object request)
    {
        var response = await client.PostAsJsonAsync("/transactions", request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("transactionId").GetGuid();
    }

    private Task<int> CountTransactionsAsync(Guid accountId) =>
        factory.WithDbContextAsync(db => db.Transactions.CountAsync(t => t.AccountId == accountId));

    public static TheoryData<decimal> AmountsOutsideTheStorageContract => new()
    {
        0.001m,
        0.00001m,
        1.234m,
        1.23456m,
        10000000000000000m,
        decimal.MaxValue
    };

    public static TheoryData<decimal> AmountsWithinTheStorageContract => new()
    {
        0.01m,
        1.23m,
        1.2300m,
        9999999999999999.99m,
        100000000000000m
    };

    [Fact]
    public async Task Post_persists_transaction_and_get_returns_it_with_context()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var client = factory.CreateClientFor(tenantId);

        var response = await client.PostAsJsonAsync(
            "/transactions", Request(accountId, Noon, externalId: "ext-1", amount: 5400.50m));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var transactionId = (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("transactionId").GetGuid();
        Assert.EndsWith($"/transactions/{transactionId}", response.Headers.Location!.ToString());

        var body = await client.GetFromJsonAsync<JsonElement>($"/transactions/{transactionId}");

        Assert.Equal(accountId, body.GetProperty("accountId").GetGuid());
        Assert.Equal("ext-1", body.GetProperty("externalTransactionId").GetString());
        Assert.Equal(5400.50m, body.GetProperty("amount").GetDecimal());
        Assert.Equal("PLN", body.GetProperty("currency").GetString());
        Assert.Equal("merchant-1", body.GetProperty("merchantId").GetString());
        Assert.Equal(Noon, body.GetProperty("occurredAt").GetDateTimeOffset());

        var context = body.GetProperty("context");
        Assert.Equal(1, context.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(0, context.GetProperty("transactionsLast24Hours").GetInt32());
        Assert.Equal(0m, context.GetProperty("amountSpentTodaySameCurrency").GetDecimal());
        Assert.Equal(JsonValueKind.Null, context.GetProperty("minutesSinceLastTransaction").ValueKind);
        Assert.True(context.GetProperty("isNewMerchant").GetBoolean());
    }

    [Fact]
    public async Task Context_is_stored_as_jsonb_and_round_trips()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var client = factory.CreateClientFor(tenantId);
        await PostOkAsync(client, Request(accountId, Noon.AddMinutes(-30)));
        var transactionId = await PostOkAsync(client, Request(accountId, Noon));

        var columnType = await factory.WithDbContextAsync(db => db.Database
            .SqlQuery<string>($"SELECT pg_typeof(context)::text AS \"Value\" FROM transactions WHERE id = {transactionId}")
            .SingleAsync());
        var loaded = await factory.WithDbContextAsync(db => db.Transactions.AsNoTracking().SingleAsync(t => t.Id == transactionId));

        Assert.Equal("jsonb", columnType);
        Assert.Equal(1, loaded.Context.TransactionsLastHour);
        Assert.Equal(30d, loaded.Context.MinutesSinceLastTransaction);
        Assert.False(loaded.Context.IsNewMerchant);
        Assert.NotEqual(default, loaded.Context.CalculatedAt);
    }

    [Fact]
    public async Task Context_is_stored_under_the_agreed_json_keys()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await PostOkAsync(factory.CreateClientFor(tenantId), Request(accountId, Noon));

        var stored = await factory.WithDbContextAsync(db => db.Database
            .SqlQuery<string>($"SELECT context::text AS \"Value\" FROM transactions WHERE id = {transactionId}")
            .SingleAsync());

        // Stored rows depend on these names; changing one requires a data migration, not just a rename.
        string[] expected =
        [
            "amountSpentTodaySameCurrency", "calculatedAt", "isNewMerchant", "minutesSinceLastTransaction",
            "schemaVersion", "transactionsLast24Hours", "transactionsLast5Minutes", "transactionsLastHour"
        ];
        var keys = JsonDocument.Parse(stored).RootElement.EnumerateObject().Select(p => p.Name).Order();
        Assert.Equal(expected, keys);
    }

    [Fact]
    public async Task Context_counts_only_preceding_transactions_of_the_same_account()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var client = factory.CreateClientFor(tenantId);

        await PostOkAsync(client, Request(accountId, Noon.AddHours(-30), amount: 1000m)); // outside 24h, previous day
        await PostOkAsync(client, Request(accountId, Noon.AddHours(-13), amount: 70m));   // inside 24h, previous UTC day
        await PostOkAsync(client, Request(accountId, Noon.AddHours(-2), amount: 50m));
        await PostOkAsync(client, Request(accountId, Noon.AddMinutes(-30), amount: 20m, currency: "EUR"));
        await PostOkAsync(client, Request(accountId, Noon.AddMinutes(-2), amount: 10m));
        await PostOkAsync(client, Request(accountId, Noon.AddMinutes(10), amount: 999m)); // later than the tested one

        // History of another account must not leak in.
        var (otherTenantId, otherAccountId) = await factory.CreateTenantWithAccountAsync();
        await PostOkAsync(factory.CreateClientFor(otherTenantId), Request(otherAccountId, Noon.AddMinutes(-1)));

        var transactionId = await PostOkAsync(client, Request(accountId, Noon, merchantId: "merchant-new"));

        var context = (await client.GetFromJsonAsync<JsonElement>($"/transactions/{transactionId}")).GetProperty("context");
        Assert.Equal(1, context.GetProperty("transactionsLast5Minutes").GetInt32());
        Assert.Equal(2, context.GetProperty("transactionsLastHour").GetInt32());
        Assert.Equal(4, context.GetProperty("transactionsLast24Hours").GetInt32());
        Assert.Equal(60m, context.GetProperty("amountSpentTodaySameCurrency").GetDecimal()); // 50 + 10 PLN; EUR and yesterday excluded
        Assert.Equal(2d, context.GetProperty("minutesSinceLastTransaction").GetDouble());
        Assert.True(context.GetProperty("isNewMerchant").GetBoolean());
    }

    [Fact]
    public async Task Context_preserves_the_exact_sum_of_fractional_amounts()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var client = factory.CreateClientFor(tenantId);

        await PostOkAsync(client, Request(accountId, Noon.AddMinutes(-2), amount: 0.10m));
        await PostOkAsync(client, Request(accountId, Noon.AddMinutes(-1), amount: 0.20m));
        var transactionId = await PostOkAsync(client, Request(accountId, Noon, amount: 0.01m));

        var body = await client.GetFromJsonAsync<JsonElement>($"/transactions/{transactionId}");

        Assert.Equal(0.30m, body.GetProperty("context").GetProperty("amountSpentTodaySameCurrency").GetDecimal());
    }

    [Fact]
    public async Task Concurrent_registrations_on_one_account_see_each_other()
    {
        const int parallel = 8;
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();

        // Every request is held right before it locks the account until all of them have started their
        // database transactions, so they really compete for the lock at the same time.
        var barrier = new TestBarrier(parallel);
        using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.AddScoped<IAccountRepository>(provider => new AccountRepositoryWithBarrier(
                ActivatorUtilities.CreateInstance<AccountRepository>(provider), barrier))));
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());

        var responses = await Task.WhenAll(Enumerable.Range(0, parallel).Select(i =>
            client.PostAsJsonAsync("/transactions", Request(accountId, Noon.AddSeconds(i)))));

        Assert.Equal(parallel, barrier.Arrived);
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));

        // ReceivedAt is read under the lock from the test clock, which moves on with every read, so its
        // order is the order in which the lock was granted, whatever the machine's clock does. Each
        // context must count exactly the transactions registered before it that also occurred earlier.
        var stored = await factory.WithDbContextAsync(db => db.Transactions.AsNoTracking()
            .Where(t => t.AccountId == accountId).ToListAsync());
        Assert.Equal(parallel, stored.Count);
        Assert.Equal(parallel, stored.Select(t => t.ReceivedAt).Distinct().Count());
        foreach (var transaction in stored)
        {
            var visible = stored.Count(other =>
                other.ReceivedAt < transaction.ReceivedAt && other.OccurredAt < transaction.OccurredAt);
            Assert.Equal(visible, transaction.Context.TransactionsLastHour);
            Assert.Equal(visible == 0, transaction.Context.IsNewMerchant);
        }
    }

    [Fact]
    public async Task Concurrent_duplicates_create_exactly_one_transaction()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var client = factory.CreateClientFor(tenantId);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            client.PostAsJsonAsync("/transactions", Request(accountId, Noon, externalId: "same"))));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1, await CountTransactionsAsync(accountId));
    }

    [Fact]
    public async Task Duplicate_external_transaction_id_for_the_account_is_rejected()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var client = factory.CreateClientFor(tenantId);
        await PostOkAsync(client, Request(accountId, Noon, externalId: "dup-1"));

        var second = await client.PostAsJsonAsync("/transactions", Request(accountId, Noon.AddMinutes(1), externalId: "dup-1"));

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(1, await CountTransactionsAsync(accountId));
    }

    [Fact]
    public async Task Other_tenant_can_neither_write_to_nor_read_from_the_account()
    {
        var (ownerTenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var (intruderTenantId, _) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await PostOkAsync(factory.CreateClientFor(ownerTenantId), Request(accountId, Noon));
        var intruder = factory.CreateClientFor(intruderTenantId);

        var write = await intruder.PostAsJsonAsync("/transactions", Request(accountId, Noon.AddMinutes(1)));
        var read = await intruder.GetAsync($"/transactions/{transactionId}");

        Assert.Equal(HttpStatusCode.NotFound, write.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(1, await CountTransactionsAsync(accountId));
    }

    [Fact]
    public async Task Suspended_tenant_is_told_so_when_it_writes_to_its_own_account()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        await factory.SuspendTenantAsync(tenantId);

        var write = await factory.CreateClientFor(tenantId).PostAsJsonAsync("/transactions", Request(accountId, Noon));

        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        var problem = await write.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Tenant is suspended.", problem.GetProperty("title").GetString());
        Assert.Equal(0, await CountTransactionsAsync(accountId));
    }

    [Fact]
    public async Task Tenant_reactivated_right_after_the_refusal_is_still_told_about_the_suspension()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        await factory.SuspendTenantAsync(tenantId);
        using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.AddScoped<IAccountRepository>(provider => new AccountRepositoryWithChangeAfterRefusal(
                ActivatorUtilities.CreateInstance<AccountRepository>(provider),
                () => factory.ReactivateTenantAsync(tenantId)))));
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());

        var refused = await client.PostAsJsonAsync("/transactions", Request(accountId, Noon));

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(0, await CountTransactionsAsync(accountId));
        await PostOkAsync(client, Request(accountId, Noon)); // it really was reactivated in between
    }

    [Fact]
    public async Task Suspended_tenant_cannot_tell_a_foreign_account_from_an_unknown_one()
    {
        var (tenantId, _) = await factory.CreateTenantWithAccountAsync();
        var (_, foreignAccountId) = await factory.CreateTenantWithAccountAsync();
        await factory.SuspendTenantAsync(tenantId);
        var client = factory.CreateClientFor(tenantId);

        var foreign = await client.PostAsJsonAsync("/transactions", Request(foreignAccountId, Noon));
        var unknown = await client.PostAsJsonAsync("/transactions", Request(Guid.NewGuid(), Noon));

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(await ProblemWithoutTraceIdAsync(unknown), await ProblemWithoutTraceIdAsync(foreign));

        static async Task<string> ProblemWithoutTraceIdAsync(HttpResponseMessage response)
        {
            var problem = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            problem.Remove("traceId");
            return problem.ToJsonString();
        }
    }

    [Fact]
    public async Task Suspension_of_the_owner_is_not_revealed_to_another_tenant()
    {
        var (ownerTenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var (intruderTenantId, _) = await factory.CreateTenantWithAccountAsync();
        await factory.SuspendTenantAsync(ownerTenantId);

        var write = await factory.CreateClientFor(intruderTenantId)
            .PostAsJsonAsync("/transactions", Request(accountId, Noon));

        Assert.Equal(HttpStatusCode.NotFound, write.StatusCode);
    }

    [Fact]
    public async Task Missing_tenant_header_is_unauthorized()
    {
        var (_, accountId) = await factory.CreateTenantWithAccountAsync();
        var client = factory.CreateClient();

        var write = await client.PostAsJsonAsync("/transactions", Request(accountId, Noon));
        var read = await client.GetAsync($"/transactions/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.Unauthorized, write.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
        Assert.Equal(0, await CountTransactionsAsync(accountId));
    }

    [Theory]
    [InlineData(0, "PLN", "merchant-1")]
    [InlineData(-5, "PLN", "merchant-1")]
    [InlineData(10, "pln", "merchant-1")]
    [InlineData(10, "PLNX", "merchant-1")]
    [InlineData(10, "PLN", "")]
    public async Task Invalid_transaction_is_rejected_and_not_stored(decimal amount, string currency, string merchantId)
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();

        var response = await factory.CreateClientFor(tenantId).PostAsJsonAsync(
            "/transactions", Request(accountId, Noon, amount: amount, currency: currency, merchantId: merchantId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountTransactionsAsync(accountId));
    }

    [Theory]
    [MemberData(nameof(AmountsOutsideTheStorageContract))]
    public async Task Amount_outside_the_storage_contract_is_rejected_and_not_stored(decimal amount)
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();

        var response = await factory.CreateClientFor(tenantId).PostAsJsonAsync(
            "/transactions", Request(accountId, Noon, amount: amount));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountTransactionsAsync(accountId));
    }

    [Theory]
    [MemberData(nameof(AmountsWithinTheStorageContract))]
    public async Task Amount_within_the_storage_contract_round_trips_without_rounding(decimal amount)
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var client = factory.CreateClientFor(tenantId);

        var transactionId = await PostOkAsync(client, Request(accountId, Noon, amount: amount));
        var body = await client.GetFromJsonAsync<JsonElement>($"/transactions/{transactionId}");

        Assert.Equal(amount, body.GetProperty("amount").GetDecimal());
        Assert.Equal(1, await CountTransactionsAsync(accountId));
    }

    [Fact]
    public async Task Rejected_amount_tells_the_client_what_is_wrong()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();

        var response = await factory.CreateClientFor(tenantId).PostAsJsonAsync(
            "/transactions", Request(accountId, Noon, amount: 1.234m));

        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Invalid transaction.", problem.GetProperty("title").GetString());
        Assert.Equal("Amount must have at most 2 decimal places.", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Amount_limit_in_the_error_message_does_not_depend_on_the_server_culture()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var previous = CultureInfo.DefaultThreadCurrentCulture;
        CultureInfo.DefaultThreadCurrentCulture = new CultureInfo("pl-PL");
        try
        {
            var response = await factory.CreateClientFor(tenantId).PostAsJsonAsync(
                "/transactions", Request(accountId, Noon, amount: 10000000000000000m));

            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Amount must not exceed 9999999999999999.99.", problem.GetProperty("detail").GetString());
        }
        finally
        {
            CultureInfo.DefaultThreadCurrentCulture = previous;
        }
    }

    [Fact]
    public async Task OpenApi_describes_the_request_amount_as_a_number()
    {
        var document = await factory.CreateClient().GetFromJsonAsync<JsonElement>("/openapi/v1.json");

        var amount = document.GetProperty("components").GetProperty("schemas")
            .GetProperty("CreateTransactionCommand").GetProperty("properties").GetProperty("amount");
        Assert.Contains("number", amount.GetProperty("type").ToString());
    }

    [Fact]
    public async Task OpenApi_describes_a_timestamp_as_a_date_time_string()
    {
        var document = await factory.CreateClient().GetFromJsonAsync<JsonElement>("/openapi/v1.json");

        var occurredAt = document.GetProperty("components").GetProperty("schemas")
            .GetProperty("CreateTransactionCommand").GetProperty("properties").GetProperty("occurredAt");
        Assert.Equal("string", occurredAt.GetProperty("type").GetString());
        Assert.Equal("date-time", occurredAt.GetProperty("format").GetString());
    }

    [Fact]
    public async Task OpenApi_matches_what_the_endpoints_accept_and_answer()
    {
        var document = await factory.CreateClient().GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        var schemas = document.GetProperty("components").GetProperty("schemas");

        var required = schemas.GetProperty("CreateTransactionCommand").GetProperty("required")
            .EnumerateArray().Select(name => name.GetString()).ToArray();
        Assert.Contains("occurredAt", required);
        Assert.DoesNotContain("merchantCategory", required);

        // tests/contracts/analysis-preview.request.json sends its amounts as strings.
        var previewAmount = schemas.GetProperty("PreviewAnalysisRequest").GetProperty("properties").GetProperty("amount");
        var median = schemas.GetProperty("ProfileData").GetProperty("properties").GetProperty("medianAmount");
        foreach (var amount in new[] { previewAmount, median })
            Assert.Equal(["number", "string"], amount.GetProperty("type").EnumerateArray().Select(type => type.GetString()).Order());

        foreach (var status in new[] { "403", "415" })
            Assert.Contains(document.GetProperty("paths").EnumerateObject(), path =>
                path.Name.TrimEnd('/') == "/transactions"
                && path.Value.GetProperty("post").GetProperty("responses").TryGetProperty(status, out _));
    }

    [Theory]
    [InlineData("123e-2")]
    [InlineData("1.2300e0")]
    public async Task Amount_in_exponent_notation_round_trips_without_rounding(string amountJson)
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var client = factory.CreateClientFor(tenantId);
        using var request = RequestWithRawAmount(accountId, amountJson);

        var response = await client.PostAsync("/transactions", request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var transactionId = (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("transactionId").GetGuid();
        var body = await client.GetFromJsonAsync<JsonElement>($"/transactions/{transactionId}");

        Assert.Equal(1.23m, body.GetProperty("amount").GetDecimal());
        Assert.Equal(1, await CountTransactionsAsync(accountId));
    }

    [Theory]
    [InlineData("9999999999999999.990000000000001")]    // 31 digits: the default reader rounds it to ...99.99
    [InlineData("9999999999999999990000000000001e-15")] // the same value in exponent notation
    [InlineData("1.000000000000000000000000000001")]    // would be stored as 1.00
    [InlineData("\"9999999999999999.990000000000001\"")] // a number in a string is read the same way
    [InlineData("1e400")]                                // beyond any decimal
    [InlineData("1e9999999999999999999")]                // an exponent beyond a long
    [InlineData("10e9223372036854775807")]               // the largest long: overflowed into a 500
    [InlineData("1.5e-9223372036854775808")]             // the smallest long: was read as 0
    [InlineData("0e-400")]                               // zero, so exact, but still not a valid amount
    public async Task Amount_with_more_digits_than_a_decimal_holds_is_rejected_instead_of_rounded(string amountJson)
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        using var request = RequestWithRawAmount(accountId, amountJson);

        var response = await factory.CreateClientFor(tenantId).PostAsync("/transactions", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountTransactionsAsync(accountId));
    }

    [Fact]
    public async Task Too_long_identifier_is_rejected_instead_of_failing_in_the_database()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();

        var response = await factory.CreateClientFor(tenantId).PostAsJsonAsync(
            "/transactions", Request(accountId, Noon, externalId: new string('x', 101)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountTransactionsAsync(accountId));
    }

    [Theory]
    [InlineData("externalTransactionId", "ExternalTransactionId")]
    [InlineData("merchantId", "MerchantId")] // also used in the history query, before the transaction is created
    [InlineData("merchantCategory", "MerchantCategory")]
    public async Task Text_with_a_nul_character_is_rejected_instead_of_failing_in_the_database(string field, string name)
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var request = JsonSerializer.SerializeToNode(Request(accountId, Noon))!;
        request[field] = "a\0b";

        var response = await factory.CreateClientFor(tenantId).PostAsJsonAsync("/transactions", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal($"{name} must not contain a NUL character.", problem.GetProperty("detail").GetString());
        Assert.Equal(0, await CountTransactionsAsync(accountId));
    }

    [Fact]
    public async Task Missing_account_id_is_an_invalid_request_and_not_an_unknown_account()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var request = JsonSerializer.SerializeToNode(Request(accountId, Noon))!.AsObject();
        request.Remove("accountId");

        var response = await factory.CreateClientFor(tenantId).PostAsJsonAsync("/transactions", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("AccountId is required.", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Missing_occurred_at_is_rejected()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();

        var response = await factory.CreateClientFor(tenantId).PostAsJsonAsync(
            "/transactions", Request(accountId, default));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountTransactionsAsync(accountId));
    }

    [Theory]
    [InlineData("2026-11-10T12:00:00")] // read in the server's time zone by default
    [InlineData("2026-11-10T12:00")]
    [InlineData("2026-11-10T12:00Z")]      // no seconds, and
    [InlineData("2026-11-10T13:00:00+01")] // no minutes of the offset: not a date-time of RFC 3339
    [InlineData("2026-11-10")]
    [InlineData("noon")]
    public async Task Occurred_at_that_is_not_a_complete_date_time_is_rejected(string occurredAt)
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();

        var response = await PostWithOccurredAtAsync(tenantId, accountId, occurredAt);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountTransactionsAsync(accountId));
    }

    [Theory]
    [InlineData("2026-11-10T12:00:00Z")]
    [InlineData("2026-11-10T13:00:00+01:00")]
    [InlineData("2026-11-10T07:00:00.000-05:00")]
    public async Task Occurred_at_with_an_offset_is_the_same_moment_everywhere(string occurredAt)
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();

        var response = await PostWithOccurredAtAsync(tenantId, accountId, occurredAt);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var stored = await factory.WithDbContextAsync(db => db.Transactions.SingleAsync(t => t.AccountId == accountId));
        Assert.Equal(Noon, stored.OccurredAt);
    }

    [Fact]
    public async Task Last_moment_of_the_calendar_is_not_stored_as_infinity()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();

        var response = await PostWithOccurredAtAsync(tenantId, accountId, "9999-12-31T23:59:59.9999999Z");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(await factory.WithDbContextAsync(db => db.Database
            .SqlQuery<bool>($"SELECT isfinite(occurred_at) AS \"Value\" FROM transactions WHERE account_id = {accountId}")
            .SingleAsync()));
    }

    private Task<HttpResponseMessage> PostWithOccurredAtAsync(Guid tenantId, Guid accountId, string occurredAt)
    {
        var request = JsonSerializer.SerializeToNode(Request(accountId, Noon))!;
        request["occurredAt"] = occurredAt;
        return factory.CreateClientFor(tenantId).PostAsJsonAsync("/transactions", request);
    }

    [Fact]
    public async Task Occurred_at_near_the_minimum_date_does_not_overflow()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var earliest = new DateTimeOffset(1, 1, 1, 5, 0, 0, TimeSpan.Zero);

        var response = await factory.CreateClientFor(tenantId).PostAsJsonAsync("/transactions", Request(accountId, earliest));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Closed_account_does_not_accept_transactions()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync(closed: true);

        var response = await factory.CreateClientFor(tenantId).PostAsJsonAsync("/transactions", Request(accountId, Noon));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(0, await CountTransactionsAsync(accountId));
    }
}
