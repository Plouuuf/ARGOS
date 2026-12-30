namespace Argos.Shared.Contracts;

// =====================================================================
// Intradef : pages de l'intranet de la Section Chimera, consultées dans le navigateur simulé.
// Création et modification réservées aux administrateurs ; une page peut être réservée à des rôles
// (rôles CONCERTO du dossier, synchronisés depuis Discord ou cochés à la main).
// =====================================================================

public sealed class IntradefPage
{
    public string Id { get; set; } = string.Empty;
    /// <summary>Adresse de la page, sans le préfixe : « portail », « doctrine/choc66 ».</summary>
    public string Address { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    /// <summary>Contenu au format Intradef : « # Titre », « ## Sous-titre », « - liste », [[adresse|lien]], **gras**.</summary>
    public string Content { get; set; } = string.Empty;
    /// <summary>Rôles autorisés (vide = tout le monde).</summary>
    public List<string> Roles { get; set; } = [];
    public bool Published { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = string.Empty;
}

/// <summary>Page existante mais réservée à d'autres rôles : l'adresse et le titre sont connus, pas le contenu.</summary>
public sealed class IntradefLockedPage
{
    public string Address { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public List<string> Roles { get; set; } = [];
}

public sealed class IntradefSnapshot
{
    public List<IntradefPage> Pages { get; set; } = [];
    public List<IntradefLockedPage> Locked { get; set; } = [];
    public bool CanEdit { get; set; }
    public string Home { get; set; } = IntradefAddress.Home;
    public DateTimeOffset ServerTime { get; set; }
}

public static class IntradefAddress
{
    public const string Host = "intradef.chimera";
    public const string Home = "portail";

    /// <summary>« https://intradef.chimera/Doctrine CHOC66/ » → « doctrine-choc66 ». Vide = page d'accueil.</summary>
    public static string Normalize(string? raw)
    {
        var a = (raw ?? string.Empty).Trim();
        foreach (var prefix in new[] { "https://", "http://", "intradef://" })
            if (a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) a = a[prefix.Length..];
        if (a.StartsWith(Host, StringComparison.OrdinalIgnoreCase)) a = a[Host.Length..];
        var parts = a.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => TextSearch.Normalize(p).Replace(' ', '-'))
            .Where(p => p.Length > 0);
        var result = string.Join('/', parts);
        return result.Length == 0 ? Home : result;
    }

    public static string Display(string address) => $"{Host}/{Normalize(address)}";
}

/// <summary>Contenu d'une page découpé en blocs (titres, paragraphes, listes), avec les liens repérés.</summary>
public static class IntradefMarkup
{
    public enum BlockKind { Title, Subtitle, Paragraph, Bullet }

    /// <summary>Morceau de texte : simple, gras, ou lien vers une adresse Intradef.</summary>
    public sealed record Span(string Text, bool Bold = false, string? Link = null);

    public sealed record Block(BlockKind Kind, IReadOnlyList<Span> Spans);

    public static List<Block> Parse(string? content)
    {
        var blocks = new List<Block>();
        var paragraph = new List<string>();
        void Flush()
        {
            if (paragraph.Count == 0) return;
            blocks.Add(new Block(BlockKind.Paragraph, Inline(string.Join(" ", paragraph))));
            paragraph.Clear();
        }
        foreach (var raw in (content ?? string.Empty).Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) { Flush(); continue; }
            if (line.StartsWith("## ")) { Flush(); blocks.Add(new Block(BlockKind.Subtitle, Inline(line[3..]))); }
            else if (line.StartsWith("# ")) { Flush(); blocks.Add(new Block(BlockKind.Title, Inline(line[2..]))); }
            else if (line.StartsWith("- ") || line.StartsWith("* ")) { Flush(); blocks.Add(new Block(BlockKind.Bullet, Inline(line[2..]))); }
            else paragraph.Add(line);
        }
        Flush();
        return blocks;
    }

    /// <summary>« Voir [[doctrine|la doctrine]] et **le règlement** » → texte, lien, texte, gras.</summary>
    public static List<Span> Inline(string text)
    {
        var spans = new List<Span>();
        var i = 0;
        while (i < text.Length)
        {
            var link = text.IndexOf("[[", i, StringComparison.Ordinal);
            var bold = text.IndexOf("**", i, StringComparison.Ordinal);
            var next = new[] { link, bold }.Where(x => x >= 0).DefaultIfEmpty(-1).Min();
            if (next < 0) { spans.Add(new Span(text[i..])); break; }
            if (next > i) spans.Add(new Span(text[i..next]));
            if (next == link)
            {
                var end = text.IndexOf("]]", link + 2, StringComparison.Ordinal);
                if (end < 0) { spans.Add(new Span(text[link..])); break; }
                var inner = text[(link + 2)..end];
                var bar = inner.IndexOf('|');
                var address = bar >= 0 ? inner[..bar] : inner;
                var label = bar >= 0 ? inner[(bar + 1)..] : inner;
                spans.Add(new Span(label.Trim(), Link: IntradefAddress.Normalize(address)));
                i = end + 2;
            }
            else
            {
                var end = text.IndexOf("**", bold + 2, StringComparison.Ordinal);
                if (end < 0) { spans.Add(new Span(text[bold..])); break; }
                spans.Add(new Span(text[(bold + 2)..end], Bold: true));
                i = end + 2;
            }
        }
        return spans.Where(s => s.Text.Length > 0).ToList();
    }
}
