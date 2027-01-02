using ACI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ACI.Infrastructure.Persistence.Configurations;

internal sealed class AssistantConnectionConfiguration : IEntityTypeConfiguration<AssistantConnection>
{
    public void Configure(EntityTypeBuilder<AssistantConnection> builder)
    {
        builder.ToTable("AssistantConnections");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Access).HasMaxLength(10).IsRequired();
        builder.Property(e => e.SignInMethod).HasMaxLength(20).IsRequired();
        builder.Property(e => e.SecurityStamp).HasMaxLength(64).IsRequired();
        builder.Property(e => e.SecretId).HasMaxLength(16).IsRequired();
        builder.Property(e => e.KeyHash).HasMaxLength(64).IsRequired();
        // A connection is found by its key's hash alone; two never share one.
        builder.HasIndex(e => e.KeyHash).IsUnique();
        builder.HasIndex(e => e.OrganizationId);
        // Deletes as a membership does: with the workspace, and an account only once its own are gone.
        builder.HasOne(e => e.Organization).WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(e => e.User).WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
