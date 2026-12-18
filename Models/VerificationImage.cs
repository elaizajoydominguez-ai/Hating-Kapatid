using System.ComponentModel.DataAnnotations;

namespace HatingKapatid.Models
{
    public class VerificationImage
    {
        [Key]
        public int Id { get; set; }

        public int VerificationId { get; set; }

        [Required]
        public string FileName { get; set; } = "";

        [Required]
        public string ContentType { get; set; } = "";

        [Required]
        public byte[] ImageData { get; set; } = Array.Empty<byte>();

        public Verification Verification { get; set; } = null!;
    }
}