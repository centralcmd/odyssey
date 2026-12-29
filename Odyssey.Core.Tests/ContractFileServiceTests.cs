using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Odyssey.Context;
using Odyssey.Testing.FileStorage;
using Odyssey.Core;
using Odyssey.Core.Finance;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using Xunit;
using ContractType = Odyssey.Dtos.Finance.ContractType;

namespace Odyssey.Core.Tests;

/// <summary>
/// A contract's document links: the archived contract that still takes one, the duplicate and cap refusals, and the
/// list. What a document is — its type, dates and issuer — belongs to the file (<see cref="FileDetailsServiceTests"/>).
/// </summary>
public class ContractFileServiceTests
{
    private const string TestUserId = "test-user";
    private static readonly DateTime FixedToday = new(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc);

    private readonly OdysseyContext journal = TestContextFactory.CreateJournal();

    private sealed class StubCaps(int maxFilesPerContract) : ISystemSettingsLookup
    {
        public Task<FinanceRequestCaps> GetRequestCapsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new FinanceRequestCaps(25, maxFilesPerContract, 500, 1000));


        public Task<ContractSummarySettings> GetContractSummarySettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ContractSummarySettings(45, 45, 6));
    }

    private ContractService CreateService(OdysseyContext context, int maxFilesPerContract = 50) =>
        new(context, TestContextFactory.ContactLookup(journal), new FakeTimeProvider(FixedToday),
            NullLogger<ContractService>.Instance);

    private ContractPartyService Parties(OdysseyContext context, int maxFilesPerContract = 50) =>
        new(context, TestContextFactory.ContactLookup(journal), new FakeTimeProvider(FixedToday),
            new StubCaps(maxFilesPerContract), NullLogger<ContractPartyService>.Instance);

    private ContractFileService Files(OdysseyContext context, int maxFilesPerContract = 50) =>
        new(context, new FakeTimeProvider(FixedToday), new StubCaps(maxFilesPerContract));

    private ContractSummaryService Summaries(OdysseyContext context, int maxFilesPerContract = 50) =>
        new(context, new FakeTimeProvider(FixedToday), new StubCaps(maxFilesPerContract));

    private static NewContract NewContractRequest() => new()
    {
        Name = "Service agreement",
        Type = ContractType.Service,
        StartDate = FixedToday.AddDays(-30),
        Ready = FixedToday.AddDays(-40),
        Signed = FixedToday.AddDays(-35),
    };

    private static async Task<Guid> SeedFileAsync(OdysseyContext context)
    {
        var metadata = await StoredFileFixtures.StageFileAsync(
            context, TestFileStores.For(context).Writer, [1, 2, 3], "agreement.pdf", uploadedByUserId: TestUserId,
            uploadedAtUtc: FixedToday);
        await context.SaveChangesAsync();
        return metadata.Id;
    }

    private static AttachContractFileRequest Attach(Guid fileId) => new()
    {
        FileMetadataId = fileId,
    };

    /// <summary>
    /// Archival hides a contract from the default list, it does not lock it: the closing invoice or the handover note
    /// is exactly what gets filed after an agreement ends.
    /// </summary>
    [Fact]
    public async Task AttachFile_OnAnArchivedContract_IsAllowed()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var contract = await service.Create(NewContractRequest(), userId: null);
        var fileId = await SeedFileAsync(context);

        var entity = await context.Contracts.SingleAsync(c => c.ContractId == contract.ContractId);
        entity.EndDate = FixedToday.AddDays(-1);
        entity.Archived = FixedToday;
        await context.SaveChangesAsync();

        Assert.NotNull(await Files(context).AttachFile(contract.ContractId, Attach(fileId), TestUserId));

        // And it is still archived — the write did not quietly restore it.
        Assert.NotNull((await context.Contracts.SingleAsync(c => c.ContractId == contract.ContractId)).Archived);
    }

    /// <summary>
    /// The duplicate check runs before the per-contract cap (issue #287 H3), so re-attaching a file at
    /// the cap reads as the duplicate it is rather than as "the contract is full".
    /// </summary>
    [Fact]
    public async Task AttachFile_DuplicateAtTheFileCap_IsAConflict_NotTheCap()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context, maxFilesPerContract: 1);
        var contract = await service.Create(NewContractRequest(), userId: null);
        var fileId = await SeedFileAsync(context);
        await Files(context, maxFilesPerContract: 1).AttachFile(contract.ContractId, Attach(fileId), TestUserId);

        await Assert.ThrowsAsync<DomainConflictException>(
            () => Files(context, maxFilesPerContract: 1).AttachFile(contract.ContractId, Attach(fileId), TestUserId));
    }

    // ── List ──────────────────────────────────────────────────────────────────

    /// <summary>AC 7 at the service seam — an empty list and a missing contract stay distinguishable.</summary>
    [Fact]
    public async Task GetFiles_ContractWithNoDocuments_ReturnsEmpty_MissingContractReturnsNull()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var contract = await service.Create(NewContractRequest(), userId: null);

        Assert.Empty((await Files(context).GetFiles(contract.ContractId))!);
        Assert.Null(await Files(context).GetFiles(Guid.NewGuid()));
    }

    /// <summary>AC 1 at the service seam — the list and the inlined contract collection agree.</summary>
    [Fact]
    public async Task GetFiles_AgreesFieldForFieldWithTheInlinedContractCollection()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var contract = await service.Create(NewContractRequest(), userId: null);
        var fileId = await SeedFileAsync(context);
        var file = await context.FileMetadata.SingleAsync(f => f.Id == fileId);
        file.FileType = FileType.Signed;
        file.ValidFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        file.ValidTo = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc);
        file.IssuedAt = new DateTime(2025, 12, 18, 0, 0, 0, DateTimeKind.Utc);
        file.IssuedBy = Guid.NewGuid();
        await Files(context).AttachFile(contract.ContractId, Attach(fileId), TestUserId);

        var listed = Assert.Single((await Files(context).GetFiles(contract.ContractId))!);
        var inlined = Assert.Single((await service.Get(contract.ContractId))!.Files);

        Assert.Equal((file.FileType, file.ValidFrom, file.ValidTo, file.IssuedAt, file.IssuedBy),
            (listed.FileMetadata.FileType, listed.FileMetadata.ValidFrom, listed.FileMetadata.ValidTo,
                listed.FileMetadata.IssuedAt, listed.FileMetadata.IssuedBy));
        Assert.Equal(inlined.FileMetadata, listed.FileMetadata);
        Assert.Equal(inlined.AttachedByUserId, listed.AttachedByUserId);
    }

    /// <summary>The list is scoped to its own contract.</summary>
    [Fact]
    public async Task GetFiles_ReturnsOnlyTheNamedContractsDocuments()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var contractA = await service.Create(NewContractRequest(), userId: null);
        var contractB = await service.Create(NewContractRequest(), userId: null);
        await Files(context).AttachFile(contractA.ContractId, Attach(await SeedFileAsync(context)), TestUserId);
        await Files(context).AttachFile(contractB.ContractId, Attach(await SeedFileAsync(context)), TestUserId);

        var listed = Assert.Single((await Files(context).GetFiles(contractA.ContractId))!);
        Assert.Equal(contractA.ContractId, listed.ContractId);
    }
}
