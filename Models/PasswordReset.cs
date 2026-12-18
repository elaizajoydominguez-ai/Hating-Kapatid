using System.ComponentModel.DataAnnotations;

namespace HatingKapatid.Models
{
    public class PasswordReset
    {
        [Key]
        public int Id { get; set; }

        public int AccountId { get; set; }

        [Required]
        public string CodeHash { get; set; } = "";

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime ExpiresAt { get; set; } =
            DateTime.UtcNow.AddMinutes(15);

        public int FailedAttempts { get; set; } = 0;

        public bool IsUsed { get; set; } = false;

        public Account Account { get; set; } = null!;
    }
}