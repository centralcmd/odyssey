using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Odyssey.Dtos;

namespace Odyssey.Context.ModelConfiguration;

internal sealed class ExchangeRateConfiguration : IEntityTypeConfiguration<ExchangeRate>
{
    public void Configure(EntityTypeBuilder<ExchangeRate> entity)
    {
        // 1 unit of From = Rate units of To; decimal(18,8) keeps the precision the
        // ISO minor-unit range never needs to round prematurely during conversion.
        entity.Property(rate => rate.Rate)
            .HasPrecision(MoneyBounds.ExchangeRatePrecision, MoneyBounds.ExchangeRateScale);

        // NULL is a manual row. Widened by the migration that adds a provider (issue #349 §4).
        // Readers invert fetched rows as 1 / Rate (issue #472), so a zero rate would be a divide-by-zero on
        // every conversion path. Every write path already refuses one; this closes a hand edit or a restore.
        entity.ToTable(tb =>
        {
            tb.HasCheckConstraint("CK_ExchangeRates_Provider", "`Provider` IS NULL OR `Provider` IN (1)");
            tb.HasCheckConstraint("CK_ExchangeRates_RatePositive", "`Rate` > 0");
        });

        // FK to the currency table for both ends of the pair. No cascade delete: rate rows are
        // never removed as a side effect of another change (only in-place Rate/AsOf corrections
        // or an explicit delete), so a currency should not be removable out from under them by
        // accident.
        entity.HasOne<Currency>()
            .WithMany()
            .HasForeignKey(rate => rate.FromCurrencyCode)
            .HasPrincipalKey(currency => currency.CurrencyCode)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasOne<Currency>()
            .WithMany()
            .HasForeignKey(rate => rate.ToCurrencyCode)
            .HasPrincipalKey(currency => currency.CurrencyCode)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
