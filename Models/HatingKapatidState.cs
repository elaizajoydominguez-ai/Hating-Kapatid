using System.Text.Json;

namespace HatingKapatid.Models
{
    public class HatingKapatidState
    {
        public JsonElement Accounts { get; set; }
        public JsonElement Rooms { get; set; }
    }
}
