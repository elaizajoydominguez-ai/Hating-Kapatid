using Microsoft.EntityFrameworkCore;
using HatingKapatid.Models;

namespace HatingKapatid.Data
{
    public class ApplicationDbContext : DbContext
    {
        public ApplicationDbContext(
            DbContextOptions<ApplicationDbContext> options)
            : base(options)
        {
        }

        public DbSet<Account> Accounts { get; set; }
        public DbSet<Dorm> Dorms { get; set; }
        public DbSet<DormMember> DormMembers { get; set; }
        public DbSet<Chore> Chores { get; set; }
        public DbSet<Verification> Verifications { get; set; }
        public DbSet<VerificationImage> VerificationImages { get; set; }
        public DbSet<Notification> Notifications { get; set; }
        public DbSet<PasswordReset> PasswordResets { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Account
            modelBuilder.Entity<Account>()
                .HasIndex(a => a.Email)
                .IsUnique();

            modelBuilder.Entity<Account>()
                .HasIndex(a => a.Nickname)
                .IsUnique();

            // Dorm
            modelBuilder.Entity<Dorm>()
                .HasIndex(d => d.ExternalId)
                .IsUnique()
                .HasFilter("[ExternalId] IS NOT NULL");

            modelBuilder.Entity<Dorm>()
                .HasIndex(d => d.InviteCode)
                .IsUnique();

            modelBuilder.Entity<Dorm>()
                .HasIndex(d => new { d.Name, d.Unit })
                .IsUnique();

            modelBuilder.Entity<Dorm>()
                .HasOne<Account>()
                .WithMany()
                .HasForeignKey(d => d.AdminId)
                .OnDelete(DeleteBehavior.Restrict);

            // Dorm Member
            modelBuilder.Entity<DormMember>()
                .HasIndex(m => m.AccountId)
                .IsUnique();

            modelBuilder.Entity<DormMember>()
                .HasIndex(m => new { m.DormId, m.BedNumber })
                .IsUnique();

            // Chore
            modelBuilder.Entity<Chore>()
                .HasOne(c => c.AssignedMember)
                .WithMany()
                .HasForeignKey(c => c.AssignedMemberId)
                .OnDelete(DeleteBehavior.Restrict);

            // Verification
            modelBuilder.Entity<Verification>()
                .HasOne(v => v.SubmittedBy)
                .WithMany()
                .HasForeignKey(v => v.SubmittedById)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Verification>()
                .HasOne(v => v.VerifiedBy)
                .WithMany()
                .HasForeignKey(v => v.VerifiedById)
                .OnDelete(DeleteBehavior.Restrict);

            // Notification
            modelBuilder.Entity<Notification>()
                .HasOne(n => n.Dorm)
                .WithMany()
                .HasForeignKey(n => n.DormId)
                .OnDelete(DeleteBehavior.Restrict);
        }
    }
}