using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class ProcessConfiguration : IEntityTypeConfiguration<Process>
{
    public void Configure(EntityTypeBuilder<Process> builder)
    {
        builder.ToTable("processes");
        builder.HasKey(process => process.Id);
        builder.Property(process => process.Id).ValueGeneratedNever();
        builder.Property(process => process.Name).IsRequired();
        builder.Property(process => process.DefinitionRevision).IsConcurrencyToken().HasDefaultValue(0);
        builder.Property(process => process.IsBuiltInDefault).IsRequired();
        builder.Property(process => process.IsDeleted).HasDefaultValue(false).IsRequired();
        builder.HasIndex(process => process.IsBuiltInDefault)
            .IsUnique()
            .HasFilter("\"IsBuiltInDefault\" = 1");
        builder.Property(process => process.OpenCodeModel).HasMaxLength(256);
        builder.Property(process => process.OpenCodeVariant).HasMaxLength(128);

        builder.OwnsMany(process => process.Blocks, blocks =>
        {
            blocks.ToTable("process_blocks");
            blocks.WithOwner().HasForeignKey("ProcessId");
            blocks.HasKey(block => block.Id);
            blocks.Property(block => block.Id).ValueGeneratedNever();
            blocks.Property(block => block.Position).IsRequired();
            blocks.HasIndex("ProcessId", nameof(ProcessBlock.Position));

            blocks.OwnsMany(block => block.Stages, stages =>
            {
                stages.ToTable("process_stages");
                stages.WithOwner().HasForeignKey("ProcessBlockId");
                stages.HasKey(stage => stage.Id);
                stages.Property(stage => stage.Id).ValueGeneratedNever();
                stages.Property(stage => stage.Position).IsRequired();
                stages.Property(stage => stage.Title).HasMaxLength(256).IsRequired();
                stages.Property(stage => stage.Role).HasConversion<string>().HasDefaultValue(ProcessStageRole.Standard).IsRequired();
                stages.Property(stage => stage.Instructions).IsRequired();
                stages.Property(stage => stage.Rules).HasField("rules").UsePropertyAccessMode(PropertyAccessMode.Field)
                    .HasColumnName("RulesJson").HasDefaultValueSql("'[]'").IsRequired()
                    .HasConversion(value => ProcessStageRules.ToJson(value) ?? "[]", value => ProcessStageRules.FromJson(value))
                    .Metadata.SetValueComparer(new ValueComparer<IReadOnlyList<ProcessStageRule>>(
                        (left, right) => left != null && right != null && ProcessStageRules.ToJson(left) == ProcessStageRules.ToJson(right),
                        value => (ProcessStageRules.ToJson(value) ?? "[]").GetHashCode(),
                        value => ProcessStageRules.Copy(value)));
                stages.Property(stage => stage.CompletionCriteria)
                    .HasField("completionCriteria")
                    .UsePropertyAccessMode(PropertyAccessMode.Field);
                stages.Property(stage => stage.Workflow).HasField("workflow").UsePropertyAccessMode(PropertyAccessMode.Field)
                    .HasConversion(value => value == null ? null : value.ToJson(), value => ProcessStageWorkflow.FromJson(value))
                    .Metadata.SetValueComparer(new ValueComparer<ProcessStageWorkflow?>(
                        (left, right) => (left == null ? null : left.ToJson()) == (right == null ? null : right.ToJson()),
                        value => value == null ? 0 : value.ToJson().GetHashCode(),
                        value => value == null ? null : ProcessStageWorkflow.FromJson(value.ToJson())));
                stages.Property(stage => stage.OpenCodeModelOverride).HasMaxLength(256);
                stages.Property(stage => stage.OpenCodeVariantOverride).HasMaxLength(128);
                stages.HasIndex("ProcessBlockId", nameof(ProcessStage.Position));
                stages.OwnsOne(stage => stage.BackwardLink, backwardLink =>
                {
                    backwardLink.Property(link => link.TargetStageId).HasColumnName("BackwardTargetStageId");
                    backwardLink.Property(link => link.MaxRepeats).HasColumnName("BackwardMaxRepeats");
                });
                stages.Navigation(stage => stage.BackwardLink).IsRequired(false);
            });

            blocks.Navigation(block => block.Stages)
                .HasField("stages")
                .UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        builder.Navigation(process => process.Blocks)
            .HasField("blocks")
            .UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
