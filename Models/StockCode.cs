using System.ComponentModel.DataAnnotations;

namespace MyAsset.Models;

// 상장 종목 코드 (거래소 전종목 기본정보 엑셀로 통째로 바꿔 넣는다)
public class StockCode
{
    [Key, MaxLength(6)]
    public string Code { get; set; } = "";          // 단축코드
    [MaxLength(20)]
    public string? StandardCode { get; set; }       // 표준코드
    [MaxLength(100)]
    public string Name { get; set; } = "";          // 한글 종목약명
    [MaxLength(150)]
    public string? FullName { get; set; }           // 한글 종목명
    [MaxLength(30)]
    public string? Market { get; set; }             // 시장구분
    [MaxLength(30)]
    public string? Kind { get; set; }               // 주식종류
    public DateTime UploadedAt { get; set; }
}
