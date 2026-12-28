using ClosedXML.Excel;
using Control.Core.DTOs.Report;
using Control.Infrastructure.Reports;
using FluentAssertions;

namespace Control.Tests.Unit.Reports;

public class DowntimeReportExcelTests
{
    private const int HeaderRow = 6;

    private static readonly TimeZoneInfo Moscow = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow");

    [Fact]
    public void Write_ReturnsTwoSheets()
    {
        using var book = Open(Export());

        book.Worksheets.Select(w => w.Name).Should().Equal("По причинам", "Простои");
    }

    [Theory]
    [InlineData("По причинам")]
    [InlineData("Простои")]
    public void BothSheets_HaveHeader(string name)
    {
        using var book = Open(Export());
        var sheet = book.Worksheet(name);

        sheet.Cell(1, 1).GetString().Should().Be("Анализ простоев");
        sheet.Cell(2, 1).GetString().Should().Be("Период: 21.12.2026 – 27.12.2026");
        sheet.Cell(3, 1).GetString().Should().Be("Сформирован: 27.12.2026 13:15");
        sheet.Cell(4, 1).GetString().Should().Be("Время: Europe/Moscow (UTC+03:00)");
        sheet.Cell(HeaderRow, 1).GetString().Should().Be("Причина");
    }

    [Fact]
    public void OperatorFilter_IsWrittenInHeader()
    {
        using var filtered = Open(Export() with { Operators = "Иванов И. И., Не назначен" });
        filtered.Worksheet("Простои").Cell(5, 1).GetString().Should().Be("Литейщики: Иванов И. И., Не назначен");

        using var all = Open(Export());
        all.Worksheet("Простои").Cell(5, 1).IsEmpty().Should().BeTrue();
    }

    [Fact]
    public void Reasons_RowsAndTotal()
    {
        using var book = Open(Export());
        var sheet = book.Worksheet("По причинам");

        Texts(sheet, HeaderRow, 4).Should().Equal("Причина", "Часы", "Доля", "Простоев");

        sheet.Cell(7, 1).GetString().Should().Be("Нет материала");
        sheet.Cell(7, 2).DataType.Should().Be(XLDataType.Number);
        sheet.Cell(7, 2).GetDouble().Should().Be(14.2);
        sheet.Cell(7, 2).Style.NumberFormat.Format.Should().Be("#,##0.00");
        sheet.Cell(7, 3).GetDouble().Should().BeApproximately(51120 / 54720.0, 1e-12);
        sheet.Cell(7, 3).Style.NumberFormat.Format.Should().Be("0.0%");
        sheet.Cell(7, 4).GetDouble().Should().Be(2);

        sheet.Cell(8, 1).GetString().Should().Be("Причина не указана");

        sheet.Cell(9, 1).GetString().Should().Be("Итого");
        sheet.Cell(9, 2).GetDouble().Should().Be(54720 / 3600.0);
        sheet.Cell(9, 2).Style.NumberFormat.Format.Should().Be("#,##0.00");
        sheet.Cell(9, 3).GetDouble().Should().Be(1);
        sheet.Cell(9, 4).GetDouble().Should().Be(3);
        sheet.LastRowUsed()!.RowNumber().Should().Be(9);
    }

    [Fact]
    public void Downtimes_FlatRows()
    {
        using var book = Open(Export());
        var sheet = book.Worksheet("Простои");

        Texts(sheet, HeaderRow, 6).Should().Equal(
            "Причина", "ТПА", "Начало", "Конец", "В периоде (ч)", "Литейщики");

        // Порядок строк — порядок деталей; причина и ТПА повторяются в каждой строке.
        Enumerable.Range(7, 3).Select(r => sheet.Cell(r, 1).GetString())
            .Should().Equal("Нет материала", "Нет материала", "Причина не указана");
        Enumerable.Range(7, 3).Select(r => sheet.Cell(r, 2).GetString())
            .Should().Equal("ТПА-01", "ТПА-01", "ТПА-03 (архив)");
        sheet.LastRowUsed()!.RowNumber().Should().Be(9);

        sheet.Cell(7, 3).DataType.Should().Be(XLDataType.DateTime);
        sheet.Cell(7, 3).GetDateTime().Should().Be(new DateTime(2026, 12, 21, 1, 10, 0));
        sheet.Cell(7, 3).Style.DateFormat.Format.Should().Be("dd.MM.yyyy HH:mm");
        sheet.Cell(7, 4).DataType.Should().Be(XLDataType.DateTime);
        sheet.Cell(7, 4).GetDateTime().Should().Be(new DateTime(2026, 12, 21, 6, 40, 0));
        sheet.Cell(7, 4).Style.DateFormat.Format.Should().Be("dd.MM.yyyy HH:mm");
        // Книга хранит 15 значащих цифр.
        sheet.Cell(7, 5).GetDouble().Should().BeApproximately(13200 / 3600.0, 1e-12);
        sheet.Cell(7, 5).Style.NumberFormat.Format.Should().Be("#,##0.00");
        sheet.Cell(7, 6).GetString().Should().Be("Иванов И. И., Петров П. П.");

        sheet.Cell(8, 4).GetString().Should().Be("Идёт");
        sheet.Cell(8, 6).GetString().Should().Be("Не назначен");

        sheet.AutoFilter.IsEnabled.Should().BeTrue();
        sheet.AutoFilter.Range.RangeAddress.ToString().Should().Be("A6:F9");
    }

    [Fact]
    public void Empty_HasHeadersAndZeroTotal()
    {
        var summary = new DowntimeReportDto
        {
            DateFrom = Utc(21), DateTo = Utc(27), AsOf = Utc(27, 10, 15)
        };

        using var book = Open(new DowntimeReportExport(summary, [], Moscow));

        var reasons = book.Worksheet("По причинам");
        Texts(reasons, HeaderRow, 4).Should().Equal("Причина", "Часы", "Доля", "Простоев");
        reasons.Cell(7, 1).GetString().Should().Be("Итого");
        reasons.Cell(7, 2).GetDouble().Should().Be(0);
        reasons.Cell(7, 3).GetDouble().Should().Be(0);
        reasons.Cell(7, 4).GetDouble().Should().Be(0);

        var downtimes = book.Worksheet("Простои");
        Texts(downtimes, HeaderRow, 6).Should().Equal(
            "Причина", "ТПА", "Начало", "Конец", "В периоде (ч)", "Литейщики");
        downtimes.LastRowUsed()!.RowNumber().Should().Be(HeaderRow);
    }

    // ── Данные ──

    private static DateTime Utc(int day, int hour = 0, int minute = 0) =>
        new(2026, 12, day, hour, minute, 0, DateTimeKind.Utc);

    private static DowntimeReportExport Export()
    {
        var reasonId = Guid.NewGuid();
        var summary = new DowntimeReportDto
        {
            DateFrom = Utc(21), DateTo = Utc(27), AsOf = Utc(27, 10, 15), Seconds = 54720, EventCount = 3,
            Reasons =
            [
                new() { ReasonId = reasonId, ReasonName = "Нет материала", Seconds = 51120, EventCount = 2 },
                new() { Seconds = 3600, EventCount = 1 }
            ]
        };
        var details = new[]
        {
            Details(reasonId, "ТПА-01", true,
                new DowntimeReportEventDto
                {
                    StartTime = Utc(20, 22, 10), EndTime = Utc(21, 3, 40), Seconds = 13200,
                    Operators = ["Иванов И. И.", "Петров П. П."]
                },
                new DowntimeReportEventDto { StartTime = Utc(27, 6, 15), Seconds = 37920 }),
            Details(null, "ТПА-03", false,
                new DowntimeReportEventDto { StartTime = Utc(22, 1), EndTime = Utc(22, 2), Seconds = 3600 })
        };
        return new DowntimeReportExport(summary, details, Moscow);
    }

    private static DowntimeReportDetailsDto Details(Guid? reasonId, string immName, bool isActive,
        params DowntimeReportEventDto[] events) => new()
    {
        ReasonId = reasonId,
        Imms = [new DowntimeReportImmDto { ImmName = immName, IsActive = isActive, Events = events.ToList() }]
    };

    private static XLWorkbook Open(DowntimeReportExport export) =>
        new(new MemoryStream(DowntimeReportExcel.Write(export)));

    private static IEnumerable<string> Texts(IXLWorksheet sheet, int row, int count) =>
        Enumerable.Range(1, count).Select(c => sheet.Cell(row, c).GetString());
}
