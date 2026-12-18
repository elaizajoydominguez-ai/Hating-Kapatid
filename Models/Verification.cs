using System.ComponentModel.DataAnnotations;

namespace HatingKapatid.Models
{
    public class Verification
    {
        [Key]
        public int Id { get; set; }

        public int ChoreId { get; set; }

        public int? SubmittedById { get; set; }

        public int? VerifiedById { get; set; }

        public DateTime SubmittedAt { get; set; } = DateTime.UtcNow;

        public DateTime? VerifiedAt { get; set; }

        public string Status { get; set; } = "Pending";

        public string Remarks { get; set; } = "";

        public long ClientId { get; set; }

        public string SubmittedByLabel { get; set; } = "";

        public string ApprovalsJson { get; set; } = "[]";

        public string RejectionsJson { get; set; } = "[]";

        public Chore Chore { get; set; } = null!;

        public DormMember? SubmittedBy { get; set; }

        public DormMember? VerifiedBy { get; set; }
    }
}