using System.ComponentModel.DataAnnotations;

namespace HatingKapatid.Models
{
    public class Chore
    {
        [Key]
        public int Id { get; set; }

        public int DormId { get; set; }

        public int? AssignedMemberId { get; set; }

        [Required]
        public string Title { get; set; } = "";

        public string Description { get; set; } = "";

        public DateTime Deadline { get; set; }

        public string Status { get; set; } = "Pending";

        public int AssignmentIndex { get; set; }

        public long ClientId { get; set; }

        public string Area { get; set; } = "";

        public string Frequency { get; set; } = "";

        public DateTime? CompletedAt { get; set; }

        public Dorm Dorm { get; set; } = null!;

        public DormMember? AssignedMember { get; set; }
    }
}