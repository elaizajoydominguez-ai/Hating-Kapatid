using System.ComponentModel.DataAnnotations;

namespace HatingKapatid.Models
{
    public class Notification
    {
        [Key]
        public int Id { get; set; }

        public int AccountId { get; set; }

        public int? DormId { get; set; }

        [Required]
        public string Message { get; set; } = "";

        public string Type { get; set; } = "";

        public bool IsRead { get; set; } = false;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public Account Account { get; set; } = null!;

        public Dorm? Dorm { get; set; }
    }
}