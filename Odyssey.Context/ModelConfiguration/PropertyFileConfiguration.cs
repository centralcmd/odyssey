using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Odyssey.Context.ModelConfiguration;

internal sealed class PropertyFileConfiguration : IEntityTypeConfiguration<PropertyFile>
{
    public void Configure(EntityTypeBuilder<PropertyFile> entity)
    {
        entity.HasOne(f => f.Property)
            .WithMany(property => property.Files)
            .HasForeignKey(f => f.PropertyId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
