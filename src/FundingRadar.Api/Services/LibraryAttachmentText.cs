#nullable enable

using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using ExcelDataReader;
using Scrubkit;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace FundingRadar.Api.Services;

internal static class LibraryAttachmentText
{
    private const int MaxTextLength = 500_000;

    internal static async Task<string> ReadAsync(string name, byte[] data, CancellationToken token)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        using var stream = new MemoryStream(data, writable: false);
        if (extension is ".docx" or ".pptx" or ".xlsx")
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            if (archive.Entries.Sum(entry => entry.Length) > 128L * 1024 * 1024)
                throw new InvalidDataException("Expanded Office file exceeds the extraction limit.");
            if (extension != ".xlsx") return ReadXml(archive, extension, token);
        }

        stream.Position = 0;
        return extension switch
        {
            ".pdf" => ReadPdf(data, token),
            ".xls" or ".xlsx" => ReadSpreadsheet(stream, token),
            ".doc" or ".ppt" => await ReadLegacyAsync(extension, data, token),
            _ => ""
        };
    }

    private static string ReadPdf(byte[] data, CancellationToken token)
    {
        using var pdf = PdfDocument.Open(data);
        var text = new StringBuilder();
        foreach (var page in pdf.GetPages())
        {
            token.ThrowIfCancellationRequested();
            text.AppendLine(ContentOrderTextExtractor.GetText(page));
            if (text.Length >= MaxTextLength) break;
        }
        return Limit(text);
    }

    private static string ReadSpreadsheet(Stream stream, CancellationToken token)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var reader = ExcelReaderFactory.CreateReader(stream);
        var text = new StringBuilder();
        do
        {
            var sheetStart = text.Length;
            var hasValue = false;
            text.AppendLine(reader.Name);
            while (text.Length < MaxTextLength && reader.Read())
            {
                token.ThrowIfCancellationRequested();
                for (var i = 0; i < reader.FieldCount && text.Length < MaxTextLength; i++)
                {
                    if (reader.GetValue(i) is { } cell)
                    {
                        var value = Convert.ToString(cell, CultureInfo.InvariantCulture);
                        if (!string.IsNullOrWhiteSpace(value)) hasValue = true;
                        text.Append(value).Append('\t');
                    }
                }
                text.AppendLine();
            }
            if (!hasValue) text.Length = sheetStart;
        } while (text.Length < MaxTextLength && reader.NextResult());
        return Limit(text);
    }

    private static string ReadXml(ZipArchive archive, string extension, CancellationToken token)
    {
        var parts = extension == ".docx"
            ? archive.Entries.Where(entry => entry.FullName is "word/document.xml" or "word/footnotes.xml" or "word/endnotes.xml")
            : archive.Entries.Where(entry => entry.FullName.StartsWith("ppt/slides/slide", StringComparison.Ordinal) &&
                entry.FullName.EndsWith(".xml", StringComparison.Ordinal));
        var text = new StringBuilder();
        foreach (var part in parts)
        {
            using var stream = part.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            while (text.Length < MaxTextLength && reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName is "p" or "tr")
                    text.AppendLine();
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "t") continue;
                using var element = reader.ReadSubtree();
                element.MoveToContent();
                text.Append(element.ReadElementContentAsString());
            }
            text.AppendLine();
            if (text.Length >= MaxTextLength) break;
        }
        return Limit(text);
    }

    private static async Task<string> ReadLegacyAsync(string extension, byte[] data, CancellationToken token)
    {
        var temp = Directory.CreateTempSubdirectory("fundingradar-library-");
        var path = Path.Combine(temp.FullName, "attachment" + extension);
        try
        {
            await File.WriteAllBytesAsync(path, data, token);
            var text = new LegacyOfficeExtractor().Extract(path).Text;
            return text[..Math.Min(text.Length, MaxTextLength)];
        }
        finally
        {
            File.Delete(path);
            temp.Delete();
        }
    }

    private static string Limit(StringBuilder text) => text.ToString(0, Math.Min(text.Length, MaxTextLength));
}
