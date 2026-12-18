using System.ComponentModel.DataAnnotations;

namespace HatingKapatid.Models
{
    public class Dorm
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public string Name { get; set; } = "";

        [Required]
        public string Unit { get; set; } = "";

        [Required]
        public string InviteCode { get; set; } = "";

        public int AdminId { get; set; }

        [MaxLength(100)]
        public string? ExternalId { get; set; }

        public int CycleOffset { get; set; }

        public string StateJson { get; set; } = "{}";

        public string DeletedChoreIdsJson { get; set; } = "[]";
    }
}