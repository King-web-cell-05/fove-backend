using System.ComponentModel.DataAnnotations;
using fove_backend.Models;

namespace fove_backend.DTOs.Reports;

public class ReportListQuery
{
    [Range(1, 100_000)]
    public int Page { get; set; } = 1;

    [Range(1, 100)]
    public int PageSize { get; set; } = 20;

    [EnumDataType(typeof(HazardStatus))]
    public HazardStatus? Status { get; set; }
}
