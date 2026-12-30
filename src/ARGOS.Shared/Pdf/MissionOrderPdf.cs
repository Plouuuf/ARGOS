using Argos.Shared.Contracts;

namespace Argos.Shared.Pdf;

/// <summary>Image RVB de la carte, jointe au PDF de l'ordre de mission.</summary>
public sealed record PdfImage(byte[] Rgb, int Width, int Height);

/// <summary>
/// Mise en page PDF d'un ordre de mission OPÉRA : bandeaux « DIFFUSION RESTREINTE », en-tête, informations,
/// paragraphes de l'ordre (situation, mission, exécution, moyens, transmissions), plan de la zone d'opérations,
/// repères avec leurs coordonnées de grille, et suivi de l'opération.
/// </summary>
public static class MissionOrderPdf
{
    private const double Margin = 48;
    private const double Top = 74;
    private const double Bottom = PageHeightLimit;
    private const double PageHeightLimit = SimplePdf.PageHeight - 64;
    private const double Width = SimplePdf.PageWidth - 2 * Margin;
    private static readonly (byte, byte, byte) Navy = (0x0B, 0x2A, 0x66);
    private static readonly (byte, byte, byte) Red = (0xB3, 0x26, 0x1E);
    private static readonly (byte, byte, byte) Grey = (0x55, 0x55, 0x55);
    private static readonly (byte, byte, byte) Rule = (0xC8, 0xCD, 0xD6);
    private static readonly (byte, byte, byte) Shade = (0xEE, 0xF1, 0xF6);

    public static byte[] Build(MissionOrder order, PdfImage? map, string exportedBy, DateTimeOffset now)
    {
        var pdf = new SimplePdf();
        var page = 0;
        double y = 0;

        void NewPage()
        {
            pdf.NewPage();
            page++;
            pdf.Rect(0, 0, SimplePdf.PageWidth, 22, Red);
            Centered("DIFFUSION RESTREINTE", 5, 10, true, (255, 255, 255));
            pdf.Rect(0, SimplePdf.PageHeight - 22, SimplePdf.PageWidth, 22, Red);
            Centered("DIFFUSION RESTREINTE", SimplePdf.PageHeight - 17, 10, true, (255, 255, 255));
            pdf.Text(Margin, 34, "SECTION CHIMERA · OPÉRA", 8, true, Navy);
            var right = $"{order.Numero} · page {page}";
            pdf.Text(SimplePdf.PageWidth - Margin - SimplePdf.Measure(right, 8), 34, right, 8, false, Grey);
            pdf.Line(Margin, 48, SimplePdf.PageWidth - Margin, 48, Rule);
            var foot = $"Exporté le {now.ToLocalTime():dd/MM/yyyy à HH:mm} par {exportedBy} · Ne pas diffuser hors de la Section Chimera";
            pdf.Text(Margin, SimplePdf.PageHeight - 40, foot, 7, false, Grey);
            y = Top;
        }

        void Centered(string text, double top, double size, bool bold, (byte, byte, byte) color)
            => pdf.Text((SimplePdf.PageWidth - SimplePdf.Measure(text, size, bold)) / 2, top, text, size, bold, color);

        void Need(double height)
        {
            if (y + height > Bottom) NewPage();
        }

        void Paragraph(string text, double size = 10, bool bold = false, double indent = 0, (byte, byte, byte)? color = null)
        {
            foreach (var raw in Clean(text))
            {
                var bullet = raw.StartsWith("- ", StringComparison.Ordinal);
                var line = bullet ? raw[2..] : raw;
                var heading = line.StartsWith('#');
                if (heading) line = line.TrimStart('#', ' ');
                var b = bold || heading;
                var left = indent + (bullet ? 12 : 0);
                var lines = SimplePdf.Wrap(line, size, Width - left, b);
                for (var i = 0; i < lines.Count; i++)
                {
                    Need(size + 4);
                    if (bullet && i == 0) pdf.Text(Margin + indent + 2, y, "•", size, false, color);
                    pdf.Text(Margin + left, y, lines[i], size, b, color);
                    y += size + 4;
                }
                if (line.Length == 0) y += 2;
            }
        }

        void Section(string number, string title, string text)
        {
            Need(48);
            y += 6;
            pdf.Rect(Margin, y, Width, 18, Shade);
            pdf.Rect(Margin, y, 3, 18, Navy);
            pdf.Text(Margin + 10, y + 4, $"{number}. {title}", 10.5, true, Navy);
            y += 26;
            Paragraph(string.IsNullOrWhiteSpace(text) ? "Néant." : text);
            y += 4;
        }

        NewPage();
        // En-tête de l'ordre.
        pdf.Text(Margin, y, "ORDRE DE MISSION", 20, true, Navy);
        var number = order.Numero.Length > 0 ? order.Numero : "Brouillon";
        pdf.Text(SimplePdf.PageWidth - Margin - SimplePdf.Measure(number, 13, true), y + 5, number, 13, true, Red);
        y += 28;
        foreach (var line in SimplePdf.Wrap(order.Titre, 14, Width, true))
        {
            pdf.Text(Margin, y, line, 14, true);
            y += 18;
        }
        y += 6;

        // Tableau d'informations.
        var map0 = OperaMaps.Find(order.MapId);
        var rows = new List<(string, string)>
        {
            ("Date et heure", DateText(order)),
            ("Statut", order.Statut),
            ("Carte", map0.Name),
            ("Commandement", Or(order.Commandement)),
            ("Unités engagées", Or(order.Unites)),
            ("Objectifs", order.Objectifs == 0 ? "Aucun objectif sur la carte" : $"{order.ObjectifsAtteints} atteint(s) sur {order.Objectifs} ({order.Avancement:P0})"),
            ("Rédaction", $"{Or(order.CreatedBy)}{(order.UpdatedAt > DateTimeOffset.MinValue ? $" · mis à jour le {order.UpdatedAt.ToLocalTime():dd/MM/yyyy à HH:mm} par {order.UpdatedBy}" : "")}")
        };
        foreach (var (label, value) in rows)
        {
            var lines = SimplePdf.Wrap(value, 9.5, Width - 130);
            var h = Math.Max(1, lines.Count) * 13 + 6;
            Need(h);
            pdf.Rect(Margin, y, 124, h, Shade, Rule);
            pdf.Rect(Margin + 124, y, Width - 124, h, null, Rule);
            pdf.Text(Margin + 6, y + 4, label, 9, true, Navy);
            for (var i = 0; i < lines.Count; i++) pdf.Text(Margin + 130, y + 4 + i * 13, lines[i], 9.5);
            y += h;
        }
        y += 8;

        Section("1", "SITUATION", order.Situation);
        Section("2", "MISSION", order.Mission);
        Section("3", "EXÉCUTION", order.Execution);
        Section("4", "MOYENS ET SOUTIENS", order.Moyens);
        Section("5", "COMMANDEMENT ET TRANSMISSIONS", order.Transmissions);

        // Plan de la zone d'opérations.
        NewPage();
        pdf.Text(Margin, y, "PLAN DE LA ZONE D'OPÉRATIONS", 14, true, Navy);
        y += 20;
        pdf.Text(Margin, y, $"{map0.Name} · quadrillage de 1 km · coordonnées de grille ARMA (100 m)", 9, false, Grey);
        y += 16;
        if (map is not null && map.Width > 0 && map.Height > 0)
        {
            var w = Width;
            var h = w * map.Height / map.Width;
            if (h > 420) { h = 420; w = h * map.Width / map.Height; }
            pdf.Image(map.Rgb, map.Width, map.Height, Margin + (Width - w) / 2, y, w, h);
            pdf.Rect(Margin + (Width - w) / 2, y, w, h, null, Rule, 0.8);
            y += h + 14;
        }

        if (order.Markers.Count > 0)
        {
            Need(40);
            pdf.Text(Margin, y, "Repères", 11, true, Navy);
            y += 16;
            double[] cols = [0, 150, 240, 300, 380];
            string[] heads = ["Repère", "Type", "Grille", "Statut", "Note"];
            pdf.Rect(Margin, y, Width, 15, Shade);
            for (var i = 0; i < heads.Length; i++) pdf.Text(Margin + 4 + cols[i], y + 3, heads[i], 8.5, true, Navy);
            y += 17;
            foreach (var m in order.Markers.OrderBy(m => m.Kind).ThenBy(m => m.Label, StringComparer.CurrentCulture))
            {
                var note = SimplePdf.Wrap(m.Note, 8.5, Width - cols[4] - 6);
                var label = SimplePdf.Wrap(Or(m.Label), 8.5, cols[1] - 8, true);
                var lines = Math.Max(note.Count, label.Count);
                var h = lines * 11 + 4;
                Need(h);
                for (var i = 0; i < label.Count; i++) pdf.Text(Margin + 4, y + 2 + i * 11, label[i], 8.5, true);
                pdf.Text(Margin + 4 + cols[1], y + 2, m.Kind, 8.5);
                pdf.Text(Margin + 4 + cols[2], y + 2, OperaMaps.Grid(m.X, m.Y), 8.5);
                pdf.Text(Margin + 4 + cols[3], y + 2, m.Kind is OperaKinds.Unite or OperaKinds.Objectif ? m.Status : "—", 8.5,
                    m.Status == OperaEtats.Atteint, m.Status == OperaEtats.Bloque ? Red : null);
                for (var i = 0; i < note.Count; i++) pdf.Text(Margin + 4 + cols[4], y + 2 + i * 11, note[i], 8.5, false, Grey);
                y += h;
                pdf.Line(Margin, y, Margin + Width, y, Rule, 0.3);
            }
            y += 10;
        }

        if (order.History.Count > 0)
        {
            Need(40);
            pdf.Text(Margin, y, "Suivi de l'opération", 11, true, Navy);
            y += 16;
            foreach (var h in order.History.OrderByDescending(h => h.At).Take(40))
            {
                var stamp = $"{h.At.ToLocalTime():dd/MM HH:mm}";
                var lines = SimplePdf.Wrap($"{h.Text} ({h.By})", 8.5, Width - 70);
                Need(lines.Count * 11 + 2);
                pdf.Text(Margin, y, stamp, 8.5, true, Grey);
                for (var i = 0; i < lines.Count; i++) pdf.Text(Margin + 70, y + i * 11, lines[i], 8.5);
                y += lines.Count * 11 + 2;
            }
        }

        return pdf.Build($"{order.Numero} - {order.Titre}");
    }

    public static string DateText(MissionOrder o)
        => string.IsNullOrWhiteSpace(o.DateOperation) ? "À définir"
            : DateTime.TryParse(o.DateOperation, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
                ? $"{d.ToString("dddd d MMMM yyyy", new System.Globalization.CultureInfo("fr-FR"))}{(string.IsNullOrWhiteSpace(o.Heure) ? "" : " à " + o.Heure)}"
                : o.DateOperation;

    private static string Or(string? s) => string.IsNullOrWhiteSpace(s) ? "—" : s.Trim();

    /// <summary>Texte de l'ordre sans la mise en forme (gras), ligne par ligne.</summary>
    private static IEnumerable<string> Clean(string text)
        => (text ?? string.Empty).Replace("\r", "").Replace("**", "").Split('\n').Select(l => l.TrimEnd());
}
