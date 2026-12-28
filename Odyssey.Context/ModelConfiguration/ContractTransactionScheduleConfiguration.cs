using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Odyssey.Dtos.Finance;

namespace Odyssey.Context.ModelConfiguration;

internal sealed class ContractTransactionScheduleConfiguration : IEntityTypeConfiguration<ContractTransactionSchedule>
{
    public void Configure(EntityTypeBuilder<ContractTransactionSchedule> entity)
    {
        entity.Property(schedule => schedule.ContractId).ValueGeneratedNever();

        entity.HasOne<Contract>()
            .WithOne(contract => contract.TransactionSchedule)
            .HasForeignKey<ContractTransactionSchedule>(schedule => schedule.ContractId)
            .OnDelete(DeleteBehavior.Cascade);

        // Deleting the account keeps the opt-in and puts it on hold until another account is chosen.
        entity.HasOne<Account>()
            .WithMany()
            .HasForeignKey(schedule => schedule.AccountId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.ToTable(tb => tb.HasCheckConstraint(
            "CK_ContractTransactionSchedules_AheadDays",
            $"`AheadDays` BETWEEN {ContractScheduleRules.MinAheadDays} AND {ContractScheduleRules.MaxAheadDays}"));
    }
}
