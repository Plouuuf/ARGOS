using System.IO.Compression;
using System.Text;

namespace Argos.Shared.Pdf;

/// <summary>
/// Petit générateur PDF sans dépendance : pages A4, polices standard Helvetica (accents français en WinAnsi),
/// texte justifié à gauche avec retour à la ligne, rectangles, traits et images RVB compressées.
/// Coordonnées en points, origine en haut à gauche (converties pour le PDF).
/// </summary>
public sealed class SimplePdf
{
    public const double PageWidth = 595.28;
    public const double PageHeight = 841.89;

    private readonly List<StringBuilder> _pages = [];
    private readonly List<(int Width, int Height, byte[] Data)> _images = [];
    private StringBuilder? _page;

    public int PageCount => _pages.Count;

    public void NewPage()
    {
        _page = new StringBuilder();
        _pages.Add(_page);
    }

    private StringBuilder Page => _page ?? throw new InvalidOperationException("Aucune page ouverte.");

    private static string N(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    private static string Color((byte R, byte G, byte B) c) => $"{N(c.R / 255.0)} {N(c.G / 255.0)} {N(c.B / 255.0)}";

    public void Text(double x, double y, string text, double size, bool bold = false, (byte, byte, byte)? color = null)
    {
        var c = color ?? (0, 0, 0);
        Page.Append($"BT /{(bold ? "F2" : "F1")} {N(size)} Tf {Color(c)} rg {N(x)} {N(PageHeight - y - size * 0.8)} Td (");
        foreach (var b in WinAnsi(text))
        {
            if (b is (byte)'(' or (byte)')' or (byte)'\\') Page.Append('\\');
            if (b < 32 || b > 126) Page.Append('\\').Append(Convert.ToString(b, 8).PadLeft(3, '0'));
            else Page.Append((char)b);
        }
        Page.Append(") Tj ET\n");
    }

    public void Rect(double x, double y, double w, double h, (byte, byte, byte)? fill, (byte, byte, byte)? stroke = null, double lineWidth = 0.5)
    {
        var op = fill is null ? "S" : stroke is null ? "f" : "B";
        if (fill is { } f) Page.Append(Color(f)).Append(" rg ");
        if (stroke is { } s) Page.Append(Color(s)).Append(" RG ").Append(N(lineWidth)).Append(" w ");
        Page.Append($"{N(x)} {N(PageHeight - y - h)} {N(w)} {N(h)} re {op}\n");
    }

    public void Line(double x1, double y1, double x2, double y2, (byte, byte, byte) color, double width = 0.5)
        => Page.Append($"{Color(color)} RG {N(width)} w {N(x1)} {N(PageHeight - y1)} m {N(x2)} {N(PageHeight - y2)} l S\n");

    /// <summary>Image en pixels RVB (3 octets par pixel, lignes de haut en bas), affichée dans le cadre donné.</summary>
    public void Image(byte[] rgb, int width, int height, double x, double y, double w, double h)
    {
        if (rgb.Length != width * height * 3) throw new ArgumentException("Taille d'image incohérente.", nameof(rgb));
        using var buffer = new MemoryStream();
        using (var z = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true)) z.Write(rgb);
        _images.Add((width, height, buffer.ToArray()));
        Page.Append($"q {N(w)} 0 0 {N(h)} {N(x)} {N(PageHeight - y - h)} cm /Im{_images.Count} Do Q\n");
    }

    /// <summary>Découpe le texte en lignes tenant dans la largeur donnée (les retours à la ligne sont gardés).</summary>
    public static List<string> Wrap(string text, double size, double width, bool bold = false)
    {
        var lines = new List<string>();
        foreach (var paragraph in (text ?? string.Empty).Replace("\r", "").Split('\n'))
        {
            var current = new StringBuilder();
            foreach (var word in paragraph.Split(' '))
            {
                var candidate = current.Length == 0 ? word : current + " " + word;
                if (current.Length > 0 && Measure(candidate, size, bold) > width)
                {
                    lines.Add(current.ToString());
                    current.Clear().Append(word);
                }
                else
                {
                    current.Clear().Append(candidate);
                }
                // Mot plus long que la ligne : coupé.
                while (Measure(current.ToString(), size, bold) > width && current.Length > 1)
                {
                    var cut = current.Length - 1;
                    while (cut > 1 && Measure(current.ToString()[..cut], size, bold) > width) cut--;
                    lines.Add(current.ToString()[..cut]);
                    current.Remove(0, cut);
                }
            }
            lines.Add(current.ToString());
        }
        return lines;
    }

    public static double Measure(string text, double size, bool bold = false)
    {
        var widths = bold ? BoldWidths : RegularWidths;
        double total = 0;
        foreach (var ch in text)
        {
            var c = BaseLetter(ch);
            total += c is >= ' ' and <= '~' ? widths[c - 32] : 556;
        }
        return total * size / 1000;
    }

    private static char BaseLetter(char c)
    {
        var d = c.ToString().Normalize(NormalizationForm.FormD);
        return d.Length > 0 && d[0] < 128 ? d[0] : c switch { '«' or '»' => '<', '–' => '-', '—' => 'M', '’' => '\'', '…' => 'm', _ => c };
    }

    private static readonly Dictionary<char, byte> Specials = new()
    {
        ['€'] = 0x80, ['‚'] = 0x82, ['„'] = 0x84, ['…'] = 0x85, ['‘'] = 0x91, ['’'] = 0x92, ['“'] = 0x93, ['”'] = 0x94,
        ['•'] = 0x95, ['–'] = 0x96, ['—'] = 0x97, ['œ'] = 0x9C, ['Œ'] = 0x8C, ['Ÿ'] = 0x9F, ['−'] = 0x2D, ['\u202F'] = 0xA0
    };

    /// <summary>Texte en WinAnsi (Windows-1252) ; caractères sans équivalent remplacés par « ? ».</summary>
    public static byte[] WinAnsi(string text)
    {
        var bytes = new List<byte>(text.Length);
        foreach (var ch in text)
        {
            if (Specials.TryGetValue(ch, out var b)) bytes.Add(b);
            else if (ch is >= ' ' and <= '~' or >= '\u00A0' and <= '\u00FF') bytes.Add((byte)ch);
            else if (ch == '\t') bytes.Add((byte)' ');
            else bytes.Add((byte)'?');
        }
        return [.. bytes];
    }

    public byte[] Build(string title)
    {
        var objects = new List<byte[]>();
        int Add(string s) { objects.Add(Encoding.ASCII.GetBytes(s)); return objects.Count; }
        int AddRaw(byte[] b) { objects.Add(b); return objects.Count; }

        // 1 catalogue, 2 arbre des pages, 3-4 polices, puis images, contenus et pages.
        Add("<< /Type /Catalog /Pages 2 0 R >>");
        Add("PLACEHOLDER");
        Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        var imageIds = new List<int>();
        foreach (var (w, h, data) in _images)
        {
            var head = Encoding.ASCII.GetBytes($"<< /Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {data.Length} >>\nstream\n");
            var tail = Encoding.ASCII.GetBytes("\nendstream");
            imageIds.Add(AddRaw([.. head, .. data, .. tail]));
        }
        var xobjects = imageIds.Count == 0 ? "" : "/XObject << " + string.Join(" ", imageIds.Select((id, i) => $"/Im{i + 1} {id} 0 R")) + " >> ";
        var pageIds = new List<int>();
        foreach (var page in _pages)
        {
            var content = Encoding.ASCII.GetBytes(page.ToString());
            var contentId = AddRaw([.. Encoding.ASCII.GetBytes($"<< /Length {content.Length} >>\nstream\n"), .. content, .. Encoding.ASCII.GetBytes("\nendstream")]);
            pageIds.Add(Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(PageWidth)} {N(PageHeight)}] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> {xobjects}>> /Contents {contentId} 0 R >>"));
        }
        objects[1] = Encoding.ASCII.GetBytes($"<< /Type /Pages /Kids [{string.Join(" ", pageIds.Select(p => $"{p} 0 R"))}] /Count {pageIds.Count} >>");
        var titleBytes = new byte[] { 0xFE, 0xFF }.Concat(Encoding.BigEndianUnicode.GetBytes(title)).ToArray();
        var info = AddRaw([.. Encoding.ASCII.GetBytes("<< /Producer (CHIMERA - OPERA) /Title <"), .. Encoding.ASCII.GetBytes(Convert.ToHexString(titleBytes)), .. Encoding.ASCII.GetBytes("> >>")]);

        using var output = new MemoryStream();
        void Write(byte[] b) => output.Write(b);
        Write([.. Encoding.ASCII.GetBytes("%PDF-1.4\n%"), 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Position);
            Write(Encoding.ASCII.GetBytes($"{i + 1} 0 obj\n"));
            Write(objects[i]);
            Write(Encoding.ASCII.GetBytes("\nendobj\n"));
        }
        var xref = output.Position;
        var table = new StringBuilder($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) table.Append($"{o:0000000000} 00000 n \n");
        table.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R /Info {info} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        Write(Encoding.ASCII.GetBytes(table.ToString()));
        return output.ToArray();
    }

    private static readonly int[] RegularWidths =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278,
        556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556,
        556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584
    ];

    private static readonly int[] BoldWidths =
    [
        278, 333, 474, 556, 556, 889, 722, 238, 333, 333, 389, 584, 278, 333, 278, 278,
        556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 333, 333, 584, 584, 584, 611,
        975, 722, 722, 722, 722, 667, 611, 778, 722, 278, 556, 722, 611, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 333, 278, 333, 584, 556,
        333, 556, 611, 556, 611, 556, 333, 611, 611, 278, 278, 556, 278, 889, 611, 611,
        611, 611, 389, 556, 333, 611, 556, 778, 556, 556, 500, 389, 280, 389, 584
    ];
}
