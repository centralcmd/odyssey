using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Context.Authorization;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Books;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos.Recipes;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// A file's document details over HTTP (issue #792 §12): set at upload, edited in one place, and the same on every record
/// the file is attached to.
/// </summary>
public class FileDetailsApiTests(FileDetailsApiTests.Host host) : SharedApiHostTests<FileDetailsApiTests.Host>(host)
{
    private static readonly DateTime From = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Issued = new(2025, 12, 18, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>The five as one value, so a read is compared whole.</summary>
    private sealed record Five(FileType? Type, DateTime? From = null, DateTime? To = null, DateTime? Issued = null, Guid? By = null)
    {
        public static Five Of(JsonElement file) => new(
            file.GetProperty("fileType").Deserialize<FileType?>(JsonSerializerOptions.Web),
            file.GetProperty("validFrom").Deserialize<DateTime?>(), file.GetProperty("validTo").Deserialize<DateTime?>(),
            file.GetProperty("issuedAt").Deserialize<DateTime?>(), file.GetProperty("issuedBy").Deserialize<Guid?>());

        public FileDetails ToDetails() => new()
        {
            FileType = Type!.Value,
            ValidFrom = From,
            ValidTo = To,
            IssuedAt = Issued,
            IssuedBy = By,
        };
    }

    // ── Upload (AC 1–3, 10) ──────────────────────────────────────────────────

    [Theory]
    [InlineData("Finance")]
    [InlineData("Journal")]
    [InlineData("Library")]
    public async Task An_upload_in_any_area_takes_the_five_details(string area)
    {
        var issuer = await SeedContactAsync();
        using var client = Factory.ClientFor(RolePermissions.AllClaims);

        var response = await UploadAsync(client, area,
            ("fileType", "10"), ("validFrom", Iso(From)), ("validTo", Iso(To)), ("issuedAt", Iso(Issued)), ("issuedBy", issuer.ToString()));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        var expected = new Five(FileType.InsurancePolicy, From, To, Issued, issuer);
        Assert.Equal(expected, Five.Of(created));
        Assert.Equal(expected, await ReadAsync(client, created.GetProperty("id").GetGuid()));
        var listed = (await client.GetFromJsonAsync<JsonElement>("/api/files")).GetProperty("items");
        Assert.Equal(expected, Five.Of(Assert.Single(listed.EnumerateArray())));
    }

    [Fact]
    public async Task An_upload_without_details_is_Other_and_empty()
    {
        using var client = Factory.ClientFor(RolePermissions.AllClaims);

        Assert.Equal(new Five(FileType.Other), await ReadAsync(client, await UploadedAsync(client)));
    }

    [Theory]
    [InlineData("fileType", "28", "fileType")]
    [InlineData("validTo", "2025-01-01", "ValidTo")]
    [InlineData("issuedAt", "0999-12-31", "IssuedAt")]
    [InlineData("issuedBy", "6b0f3a52-6f5e-4a7c-9a51-0f3f0f1f2f3f", "IssuedBy")]
    public async Task A_refused_upload_names_the_field_and_stores_nothing(string field, string value, string key)
    {
        using var client = Factory.ClientFor(RolePermissions.AllClaims);

        var response = await UploadAsync(client, "Finance", ("validFrom", "2026-01-01"), (field, value));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal([key], await ErrorKeysAsync(response));
        await InDbAsync(async db =>
        {
            Assert.False(await db.FileMetadata.AnyAsync());
            Assert.False(await db.StoredObjects.AnyAsync());
        });
    }

    // ── One edit, every record (AC 4, 8, 9) ──────────────────────────────────

    [Fact]
    public async Task One_edit_shows_on_all_five_finance_records_for_every_type()
    {
        var issuer = await SeedContactAsync();
        using var client = Factory.ClientFor(RolePermissions.AllClaims);
        var fileId = await UploadedAsync(client);
        var routes = await AttachEverywhereAsync(client, fileId);

        foreach (var type in Enum.GetValues<FileType>())
        {
            var expected = new Five(type, From, To, Issued, issuer);
            var put = await PutAsync(client, fileId, expected.ToDetails());

            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
            Assert.Equal(expected, Five.Of(await put.Content.ReadFromJsonAsync<JsonElement>()));
            foreach (var route in routes)
            {
                // A tax statement has no list route: its files come with the record.
                var read = await client.GetFromJsonAsync<JsonElement>(route);
                var link = Assert.Single((read.ValueKind == JsonValueKind.Array ? read : read.GetProperty("files")).EnumerateArray());
                Assert.Equal((route, expected), (route, Five.Of(link.GetProperty("fileMetadata"))));
                Assert.False(link.TryGetProperty("fileType", out _));
            }
        }
    }

    /// <summary>A client that still sends the retired link fields attaches the file, and changes nothing on it.</summary>
    [Fact]
    public async Task Attaching_leaves_the_details_alone_whatever_the_body_carries()
    {
        using var client = Factory.ClientFor(RolePermissions.AllClaims);
        var fileId = await UploadedAsync(client, ("fileType", "26"), ("validFrom", Iso(From)));
        var accountId = await SeedAccountAsync();

        var attach = await client.PostAsync($"/api/accounts/{accountId}/files",
            Json($$"""{"fileId":"{{fileId}}","fileType":2,"validFrom":null,"validTo":"2030-01-01T00:00:00Z"}"""));

        Assert.Equal(HttpStatusCode.Created, attach.StatusCode);
        Assert.Equal(new Five(FileType.Valuation, From), await ReadAsync(client, fileId));
    }

    [Fact]
    public async Task The_per_link_update_routes_are_gone()
    {
        using var client = Factory.ClientFor(RolePermissions.AllClaims);

        var paths = (await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json")).GetProperty("paths");

        foreach (var owner in new[] { "accounts", "contracts", "properties" })
        {
            var item = paths.EnumerateObject().Single(p =>
                System.Text.RegularExpressions.Regex.IsMatch(p.Name, $@"^/api/{owner}/\{{[^}}]+\}}/files/\{{[^}}]+\}}$"));
            Assert.False(item.Value.TryGetProperty("put", out _), item.Name);
        }
    }

    // ── The edit (AC 5, 6, 14) ───────────────────────────────────────────────

    [Fact]
    public async Task Details_are_replaced_whole_and_a_rename_without_them_keeps_all_five()
    {
        var issuer = await SeedContactAsync();
        using var client = Factory.ClientFor(RolePermissions.AllClaims);
        var fileId = await UploadedAsync(client, ("fileType", "2"), ("issuedBy", issuer.ToString()));
        // An inverted pair the migration kept: a rename must not be refused for it.
        await InDbAsync(async db =>
        {
            var row = await db.FileMetadata.SingleAsync();
            (row.ValidFrom, row.ValidTo) = (To, From);
            await db.SaveChangesAsync();
        });

        var rename = await client.PutAsync(Metadata(fileId), Json("""{"fileName":"renamed.pdf"}"""));

        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        Assert.Equal(new Five(FileType.Contract, To, From, null, issuer), await ReadAsync(client, fileId));

        var cleared = await client.PutAsync(Metadata(fileId), Json("""{"details":{"fileType":18}}"""));

        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Equal(new Five(FileType.Receipt), await ReadAsync(client, fileId));
    }

    [Theory]
    [InlineData("""{"validFrom":"2026-01-01T00:00:00Z"}""", null)]
    [InlineData("""{"fileType":28}""", "Details.FileType")]
    [InlineData("""{"fileType":0,"validFrom":"2026-02-01T00:00:00Z","validTo":"2026-01-01T00:00:00Z"}""", "ValidTo")]
    [InlineData("""{"fileType":0,"validFrom":"0999-12-31T00:00:00Z"}""", "ValidFrom")]
    [InlineData("""{"fileType":0,"issuedBy":"6b0f3a52-6f5e-4a7c-9a51-0f3f0f1f2f3f"}""", "IssuedBy")]
    [InlineData("""{"fileType":0,"issuedBy":{"contactId":"6b0f3a52-6f5e-4a7c-9a51-0f3f0f1f2f3f","normalizedName":"injected"}}""", null)]
    public async Task A_refused_edit_is_a_400_that_changes_nothing(string details, string? key)
    {
        using var client = Factory.ClientFor(RolePermissions.AllClaims);
        var fileId = await UploadedAsync(client, ("fileType", "3"));

        var put = await client.PutAsync(Metadata(fileId), Json($$"""{"fileName":"renamed.pdf","details":{{details}}}"""));

        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        if (key is not null)
        {
            Assert.Equal([key], await ErrorKeysAsync(put));
        }

        var file = await client.GetFromJsonAsync<JsonElement>($"/api/files/{fileId}");
        Assert.Equal(("policy.pdf", new Five(FileType.Correspondence)), (file.GetProperty("fileName").GetString(), Five.Of(file)));
        await InDbAsync(async db => Assert.False(await db.Contacts.AnyAsync()));
    }

    // ── Who may (AC 12, 13, 16) ──────────────────────────────────────────────

    /// <summary>Owner, Admin and User may set any type, <c>Statement</c> included; Guest none.</summary>
    [Theory]
    [InlineData(RoleDefinitions.Admin, HttpStatusCode.OK)]
    [InlineData(RoleDefinitions.Owner, HttpStatusCode.OK)]
    [InlineData(RoleDefinitions.User, HttpStatusCode.OK)]
    [InlineData(RoleDefinitions.Guest, HttpStatusCode.Forbidden)]
    public async Task The_edit_is_gated_on_files_update(string role, HttpStatusCode expected)
    {
        using var seeder = Factory.ClientFor(RolePermissions.AllClaims);
        var fileId = await UploadedAsync(seeder);
        using var client = Factory.ClientFor(RolePermissions.RoleClaimMap.Single(r => r.RoleName == role).Claims);

        var put = await PutAsync(client, fileId, new FileDetails { FileType = FileType.Statement });

        Assert.Equal(expected, put.StatusCode);
        Assert.Equal(new Five(expected == HttpStatusCode.OK ? FileType.Statement : FileType.Other), await ReadAsync(seeder, fileId));
    }

    [Fact]
    public async Task A_calendar_read_without_files_read_withholds_all_five()
    {
        var issuer = await SeedContactAsync();
        using var client = Factory.ClientFor(RolePermissions.AllClaims);
        var fileId = await UploadedAsync(client, ("fileType", "5"), ("validFrom", Iso(From)), ("validTo", Iso(To)),
            ("issuedAt", Iso(Issued)), ("issuedBy", issuer.ToString()));
        var eventId = await SeedEventAsync(fileId);

        Assert.Equal(new Five(FileType.Deed, From, To, Issued, issuer), await EventFileAsync(client, eventId));
        using var withoutFiles = Factory.ClientFor([PermissionClaims.CalendarRead]);
        Assert.Equal(new Five(null), await EventFileAsync(withoutFiles, eventId));
    }

    [Fact]
    public async Task A_book_and_a_recipe_read_the_five_details_of_their_files()
    {
        var contact = await SeedContactAsync();
        using var client = Factory.ClientFor(RolePermissions.AllClaims);
        var fileId = await UploadedAsync(client);
        var book = await CreatedIdAsync(client, "/api/books", "bookId",
            new NewBook { Title = "Dune", Format = BookFormat.Paperback, Status = BookStatus.Owned, MainAuthorContactId = contact, AttachmentFileIds = [fileId] });
        var recipe = await CreatedIdAsync(client, "/api/recipes", "recipeId", new NewRecipe
        {
            Title = "Soup",
            Servings = 2,
            Ingredients = [new() { Name = "water", Unit = IngredientUnit.ToTaste }],
            Steps = [new() { Text = "Boil." }],
            AttachmentFileIds = [fileId],
        });
        var expected = new Five(FileType.Warranty, From, To, Issued, contact);

        Assert.Equal(HttpStatusCode.OK, (await PutAsync(client, fileId, expected.ToDetails())).StatusCode);

        foreach (var route in (string[])[$"/api/books/{book}", $"/api/recipes/{recipe}"])
        {
            var file = Assert.Single((await client.GetFromJsonAsync<JsonElement>(route)).GetProperty("attachments").EnumerateArray());
            Assert.Equal((route, expected), (route, Five.Of(file)));
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static async Task<Guid> CreatedIdAsync<T>(HttpClient client, string route, string key, T body)
    {
        var response = await client.PostAsJsonAsync(route, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty(key).GetGuid();
    }

    // ── Shared steps ──────────────────────────────────────────────────────────────

    private static string Metadata(Guid fileId) => $"/api/files/{fileId}/metadata";

    private static string Iso(DateTime date) => date.ToString("O", CultureInfo.InvariantCulture);

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<string[]> ErrorKeysAsync(HttpResponseMessage response) =>
        [.. (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").EnumerateObject().Select(p => p.Name)];

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, string area, params (string Name, string Value)[] fields)
    {
        var part = new ByteArrayContent("%PDF-1.7 policy"u8.ToArray());
        part.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        var form = new MultipartFormDataContent { { part, "file", "policy.pdf" }, { new StringContent(area), "area" } };
        foreach (var (name, value) in fields)
        {
            form.Add(new StringContent(value), name);
        }

        return client.PostAsync("/api/files", form);
    }

    private static async Task<Guid> UploadedAsync(HttpClient client, params (string Name, string Value)[] fields)
    {
        var response = await UploadAsync(client, "Finance", fields);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid fileId, FileDetails details) =>
        client.PutAsJsonAsync(Metadata(fileId), new UpdateFileMetadataRequest { Details = details });

    private static async Task<Five> ReadAsync(HttpClient client, Guid fileId) =>
        Five.Of(await client.GetFromJsonAsync<JsonElement>($"/api/files/{fileId}"));

    private static async Task<Five> EventFileAsync(HttpClient client, Guid eventId) =>
        Five.Of(Assert.Single((await client.GetFromJsonAsync<JsonElement>($"/api/calendar-events/{eventId}"))
            .GetProperty("attachments").EnumerateArray()));

    /// <summary>Attaches the file to one record of each finance kind and returns the five reads that list it.</summary>
    private async Task<string[]> AttachEverywhereAsync(HttpClient client, Guid fileId)
    {
        var accountId = await SeedAccountAsync();
        string[] routes = [];
        await InDbAsync(async db =>
        {
            var transaction = new Transaction
            {
                AccountId = accountId,
                Amount = 1,
                CurrencyCode = "USD",
                Description = "Premium",
                TimeStamp = From,
            };
            var tax = new TaxStatement { Name = "2026", FiscalYear = 2026, StartDate = From, EndDate = To, CreatedAtUtc = From };
            var contract = new Contract { Name = "Cover", CreatedAtUtc = From };
            var property = new Property
            {
                Name = "Cabin",
                Description = "Cabin",
                Type = PropertyType.RealEstate,
                CurrencyCode = "USD",
                RealEstateDetails = new RealEstateDetails { Kind = RealEstateKind.Cabin },
            };
            db.AddRange(transaction, tax, contract, property);
            await db.SaveChangesAsync();
            routes =
            [
                $"/api/accounts/{accountId}/files", $"/api/transactions/{transaction.TransactionId}/files",
                $"/api/tax-statements/{tax.TaxStatementId}", $"/api/contracts/{contract.ContractId}/files",
                $"/api/properties/{property.PropertyId}/files",
            ];
        });

        foreach (var route in routes)
        {
            var attach = await client.PostAsync(route.EndsWith("/files", StringComparison.Ordinal) ? route : route + "/files",
                Json($$"""{"fileId":"{{fileId}}","fileMetadataId":"{{fileId}}"}"""));
            Assert.Equal((route, HttpStatusCode.Created), (route, attach.StatusCode));
        }

        return routes;
    }

    private async Task<Guid> SeedAccountAsync()
    {
        var account = new Account
        {
            Name = "Checking",
            Description = "",
            Opened = From,
            AccountType = Odyssey.Context.AccountType.CheckingAccount,
            CurrencyCode = "USD",
        };
        await InDbAsync(async db =>
        {
            db.Accounts.Add(account);
            await db.SaveChangesAsync();
        });
        return account.AccountId;
    }

    private async Task<Guid> SeedContactAsync()
    {
        var contact = new Contact
        {
            ExternalUid = $"urn:uuid:{Guid.NewGuid()}",
            NormalizedName = "ACME",
            Type = ContactType.Organization,
            OrganizationDetails = new() { LegalName = "Acme" },
        };
        await InDbAsync(async db =>
        {
            db.Contacts.Add(contact);
            await db.SaveChangesAsync();
        });
        return contact.ContactId;
    }

    private async Task<Guid> SeedEventAsync(Guid fileId)
    {
        using var client = Factory.ClientFor(RolePermissions.AllClaims);
        var calendar = await client.PostAsJsonAsync("/api/calendars", new NewCalendar { Name = "Work", Color = "#4F7DF3" });
        var calendarId = (await calendar.Content.ReadFromJsonAsync<ExistingCalendar>())!.CalendarId;
        var created = await client.PostAsJsonAsync("/api/calendar-events", new NewCalendarEvent
        {
            CalendarId = calendarId,
            Title = "Signing",
            StartDateTime = From,
            EndDateTime = From.AddHours(1),
            AttachmentFileIds = [fileId],
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<ExistingCalendarEvent>())!.CalendarEventId;
    }

    private async Task InDbAsync(Func<OdysseyContext, Task> work)
    {
        using var scope = Factory.Services.CreateScope();
        await work(scope.ServiceProvider.GetRequiredService<OdysseyContext>());
    }

    /// <summary>The class's shared host: every caller's claims travel per request (<see cref="SharedApiHostClients"/>).</summary>
    public sealed class Host() : OdysseyApiFactory([], configuration: new Dictionary<string, string?>
    {
        ["ApiDocs:Enabled"] = "true",
        ["ApiDocs:RequireLogin"] = "false",
    });
}
