using gView.Pipe.Abstraction;
using System.Globalization;
using System.Text;

namespace gView.Pipe.Plugins.Gis;

/// <summary>
/// A one-page PDF around a JPEG map (ADR 0013): the image as it is (DCTDecode), sized by its dpi, with an optional title
/// above it in Helvetica. gView Server renders no PDF, and a library for one page would be a dependency too many.
/// </summary>
static internal class GisPdf
{
    public const double TitleHeight = 28;

    public sealed record JpegInfo(int Width, int Height, int Components);

    static public byte[] FromJpeg(byte[] jpeg, double dpi, string? title)
    {
        var info = ReadJpeg(jpeg);
        var colorSpace = info.Components switch
        {
            1 => "/DeviceGray",
            3 => "/DeviceRGB",
            4 => "/DeviceCMYK",
            _ => throw new PipeException($"A JPEG with {info.Components} components can't go into a PDF")
        };
        var scale = 72.0 / (dpi > 0 ? dpi : 96);
        double imageWidth = info.Width * scale, imageHeight = info.Height * scale;
        var hasTitle = !string.IsNullOrWhiteSpace(title);
        var pageHeight = imageHeight + (hasTitle ? TitleHeight : 0);

        var content = new StringBuilder();
        content.Append($"q {N(imageWidth)} 0 0 {N(imageHeight)} 0 0 cm /Im1 Do Q\n");
        if (hasTitle)
        {
            content.Append($"BT /F1 14 Tf 8 {N(imageHeight + 9)} Td ({Text(title!)}) Tj ET\n");
        }
        var contentBytes = Encoding.Latin1.GetBytes(content.ToString());

        using var pdf = new MemoryStream();
        var offsets = new List<long>();
        void Write(string text) => pdf.Write(Encoding.Latin1.GetBytes(text));
        void Object(string body)
        {
            offsets.Add(pdf.Position);
            Write($"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }
        void Stream(string dictionary, byte[] data)
        {
            offsets.Add(pdf.Position);
            Write($"{offsets.Count} 0 obj\n<< {dictionary} /Length {data.Length} >>\nstream\n");
            pdf.Write(data);
            Write("\nendstream\nendobj\n");
        }

        Write("%PDF-1.4\n%âãÏÓ\n");
        Object("<< /Type /Catalog /Pages 2 0 R >>");
        Object("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Object($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(imageWidth)} {N(pageHeight)}] "
               + "/Resources << /XObject << /Im1 4 0 R >> /Font << /F1 6 0 R >> >> /Contents 5 0 R >>");
        Stream($"/Type /XObject /Subtype /Image /Width {info.Width} /Height {info.Height} /ColorSpace {colorSpace} /BitsPerComponent 8 /Filter /DCTDecode"
               + (info.Components == 4 ? " /Decode [1 0 1 0 1 0 1 0]" : ""), jpeg);
        Stream("", contentBytes);
        Object("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        if (!string.IsNullOrWhiteSpace(title))
        {
            Object($"<< /Title ({Text(title!)}) /Producer (gView.Pipe) >>");
        }

        var xref = pdf.Position;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            Write($"{offset.ToString("D10", CultureInfo.InvariantCulture)} 00000 n \n");
        }
        Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R{(hasTitle ? $" /Info {offsets.Count} 0 R" : "")} >>\nstartxref\n{xref}\n%%EOF\n");
        return pdf.ToArray();
    }

    /// <summary>Size and components from the frame header (SOF) of a JPEG: the server may shrink a map to its limits.</summary>
    static public JpegInfo ReadJpeg(byte[] jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            throw new PipeException("gView Server sent no JPEG for the PDF");
        }
        var i = 2;
        while (i + 9 < jpeg.Length)
        {
            if (jpeg[i] != 0xFF)
            {
                i++;
                continue;
            }
            var marker = jpeg[i + 1];
            if (marker is 0xFF or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                i += marker == 0xFF ? 1 : 2;
                continue;
            }
            var length = (jpeg[i + 2] << 8) | jpeg[i + 3];
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                return new JpegInfo((jpeg[i + 7] << 8) | jpeg[i + 8], (jpeg[i + 5] << 8) | jpeg[i + 6], jpeg[i + 9]);
            }
            i += 2 + length;
        }
        throw new PipeException("The JPEG of gView Server has no frame header");
    }

    static private string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    // a PDF string in WinAnsi (Latin-1 is close enough), with \ ( ) escaped and what Latin-1 lacks as ?
    static private string Text(string text)
    {
        var result = new StringBuilder();
        foreach (var c in text.Trim())
        {
            switch (c)
            {
                case '\\' or '(' or ')':
                    result.Append('\\').Append(c);
                    break;
                case < ' ':
                    result.Append(' ');
                    break;
                case > 'ÿ':
                    result.Append('?');
                    break;
                default:
                    result.Append(c);
                    break;
            }
        }
        return result.ToString();
    }
}
