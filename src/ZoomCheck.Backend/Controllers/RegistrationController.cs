using System.Globalization;
using System.Net;
using System.Text;
using ExcelDataReader;
using Microsoft.AspNetCore.Mvc;

namespace ZoomCheck.Backend.Controllers;

// Stateless local conversion. The answers never become roster fields or attendance events.
[ApiController, Route("api/registration"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class RegistrationController : ControllerBase
{
    [HttpPost, RequestSizeLimit(16 * 1024 * 1024)]
    public IActionResult Read(IFormFile file)
    {
        if (Request.Host.Host != "localhost" &&
            !(IPAddress.TryParse(Request.Host.Host, out var ip) && IPAddress.IsLoopback(ip)))
            return NotFound();
        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (extension is not (".xlsx" or ".xls" or ".csv")) return BadRequest();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try
        {
            using var stream = file.OpenReadStream();
            using var reader = extension == ".csv"
                ? ExcelReaderFactory.CreateCsvReader(stream, new ExcelReaderConfiguration
                    { FallbackEncoding = Encoding.GetEncoding(949), AutodetectSeparators = [',', '\t', ';'] })
                : ExcelReaderFactory.CreateReader(stream);
            var rows = new List<string[]>();
            while (reader.Read())
            {
                if (reader.FieldCount > 512 || rows.Count >= 50000) return BadRequest();
                var cells = Enumerable.Range(0, reader.FieldCount).Select(i => ReadCell(reader, i)).ToArray();
                if (cells.Any(cell => cell.Length != 0)) rows.Add(cells);
            }
            return rows.Count < 2 ? BadRequest() : Ok(rows);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
            or ExcelDataReader.Exceptions.ExcelReaderException or System.Xml.XmlException or FormatException)
        {
            return BadRequest();
        }
    }

    private static string ReadCell(IExcelDataReader reader, int i)
    {
        var value = reader.GetValue(i);
        if (value is double number && reader.GetNumberFormatString(i) is { Length: > 0 and <= 32 } format
            && format.All(c => c == '0') && number == Math.Truncate(number))
            return number.ToString(format, CultureInfo.InvariantCulture);
        return Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? "";
    }
}
