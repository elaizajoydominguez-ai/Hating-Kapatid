using System.ComponentModel.DataAnnotations;

namespace HatingKapatid.Models
{
    public class DormMember
    {
        [Key]
        public int Id { get; set; }

        public int DormId { get; set; }

        public int AccountId { get; set; }

        [Required]
        public string Name { get; set; } = "";

        [Required]
        public string Nickname { get; set; } = "";

        public int BedNumber { get; set; }

        public bool IsAdmin { get; set; }

        [MaxLength(40)]
        public string BedLabel { get; set; } = "";

        public int Assigned { get; set; }

        public int Completed { get; set; }

        public Dorm Dorm { get; set; } = null!;

        public Account Account { get; set; } = null!;
    }
}