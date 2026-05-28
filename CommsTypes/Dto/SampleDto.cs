using System.ComponentModel.DataAnnotations;

namespace Comms.Dto
{
    public class SampleUpsertRequestDto
    {
        [Required]
        [StringLength(50)]
        public string Code { get; set; }

        [StringLength(500)]
        public string Description { get; set; }
    }
}
