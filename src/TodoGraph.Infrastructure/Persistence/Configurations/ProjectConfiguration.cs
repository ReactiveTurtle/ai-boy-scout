using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> builder)
    {
        builder.ToTable("projects");
        builder.HasKey(project => project.Id);
        builder.Property(project => project.Id).ValueGeneratedNever();
        builder.Property(project => project.Name).IsRequired();
        builder.Property(project => project.FullPath).IsRequired();
        builder.OwnsMany(project => project.Tasks, tasks =>
        {
            tasks.ToTable("project_tasks");
            tasks.WithOwner().HasForeignKey("ProjectId");
            tasks.HasKey(task => task.Id);
            tasks.Property(task => task.Id).ValueGeneratedNever();
            tasks.Property(task => task.Title);
            tasks.Property(task => task.Description).IsRequired();
            tasks.Property(task => task.InitialDescription).IsRequired();
            tasks.Property(task => task.TaskNumber).HasMaxLength(128);
            tasks.Property(task => task.ParentBranch).HasMaxLength(256);
            tasks.Property(task => task.WorktreePath);
            tasks.Property(task => task.WorktreeBranch).HasMaxLength(256);
            tasks.Property(task => task.IsArchived).HasDefaultValue(false);
            tasks.Property(task => task.GitLabMergeRequestUrl);
            tasks.Property(task => task.UpdatedAt);
            tasks.OwnsMany(task => task.Images, images =>
            {
                images.ToTable("project_task_images");
                images.WithOwner().HasForeignKey("ProjectTaskId");
                images.HasKey(image => image.Id);
                images.Property(image => image.Id).ValueGeneratedNever();
                images.Property(image => image.FileName).IsRequired();
                images.Property(image => image.ContentType).IsRequired();
                images.Property(image => image.Role).HasConversion<string>();
                images.Property(image => image.Content).HasColumnType("BLOB").IsRequired();
            });
            tasks.Navigation(task => task.Images).HasField("images").UsePropertyAccessMode(PropertyAccessMode.Field);
            tasks.Ignore(task => task.CurrentProcessRun);
        });
        builder.Navigation(project => project.Tasks).HasField("tasks").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
