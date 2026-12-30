using System.Globalization;
using Argos.Services;
using Argos.Shared.Contracts;
using Argos.Shared.Pdf;
using Argos.ViewModels.Opera;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Argos.Views.Apps.Opera;

/// <summary>
/// Carte de la zone d'opérations : tuiles ARMA 3 copiées sur le serveur (sinon fond neutre), quadrillage de grille,
/// unités, objectifs, points, annotations, itinéraires et zones. Molette pour zoomer, glisser pour se déplacer,
/// clic selon l'outil choisi. Coordonnées du monde en mètres : x vers l'est, y vers le nord.
/// </summary>
public sealed class OperaMapControl : Control
{
    public static readonly StyledProperty<IOperaMapHost?> HostProperty =
        AvaloniaProperty.Register<OperaMapControl, IOperaMapHost?>(nameof(Host));

    private static readonly Dictionary<string, Bitmap?> Tiles = [];
    private static readonly HashSet<string> Loading = [];
    private static readonly SemaphoreSlim Downloads = new(6, 6);

    private double _cx, _cy, _scale = 0.05;
    private string? _fittedKey;
    private Point? _panFrom;
    private string? _dragId;
    private bool _dragged;
    private Point _pointer;
    private bool _hasPointer;

    private static readonly Typeface Font = new("Segoe UI, Helvetica Neue, Arial, Liberation Sans");
    private static readonly Typeface Bold = new("Segoe UI, Helvetica Neue, Arial, Liberation Sans", FontStyle.Normal, FontWeight.Bold);

    public OperaMapControl()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    public IOperaMapHost? Host { get => GetValue(HostProperty); set => SetValue(HostProperty, value); }

    /// <summary>Le PDF dessine la carte sans tuiles absentes du cache : il attend leur téléchargement.</summary>
    public bool WaitForTiles { get; set; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == HostProperty)
        {
            if (change.OldValue is IOperaMapHost old) old.Redraw -= OnRedraw;
            if (change.NewValue is IOperaMapHost host) host.Redraw += OnRedraw;
            _fittedKey = null;
            InvalidateVisual();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (Host is { } host) host.Redraw -= OnRedraw;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Host is { } host) { host.Redraw -= OnRedraw; host.Redraw += OnRedraw; }
    }

    private void OnRedraw() => Dispatcher.UIThread.Post(InvalidateVisual);

    // ===== Vue =====

    private Point ToScreen(double x, double y) => new((x - _cx) * _scale + Bounds.Width / 2, Bounds.Height / 2 - (y - _cy) * _scale);
    private (double X, double Y) ToWorld(Point p) => ((p.X - Bounds.Width / 2) / _scale + _cx, (Bounds.Height / 2 - p.Y) / _scale + _cy);

    /// <summary>Cadre la carte sur les repères de l'ordre (ou sur tout le terrain s'il n'y en a pas).</summary>
    public void Fit()
    {
        FitView();
        InvalidateVisual();
    }

    private void FitView()
    {
        if (Host is not { } host || Bounds.Width < 10 || Bounds.Height < 10) return;
        var size = host.MapInfo.SizeInMeters > 0 ? host.MapInfo.SizeInMeters : OperaMaps.Find(host.Order?.MapId).WorldSize;
        var points = (host.Order?.Markers.Select(m => (m.X, m.Y)) ?? [])
            .Concat(host.Order?.Lines.SelectMany(l => l.Points.Select(p => (p.X, p.Y))) ?? []).ToList();
        double minX = 0, minY = 0, maxX = size, maxY = size;
        if (points.Count > 0)
        {
            minX = points.Min(p => p.X); maxX = points.Max(p => p.X);
            minY = points.Min(p => p.Y); maxY = points.Max(p => p.Y);
            var pad = Math.Max(600, Math.Max(maxX - minX, maxY - minY) * 0.25);
            minX -= pad; maxX += pad; minY -= pad; maxY += pad;
        }
        _cx = (minX + maxX) / 2;
        _cy = (minY + maxY) / 2;
        _scale = Math.Min(Bounds.Width / (maxX - minX), Bounds.Height / (maxY - minY));
        ClampScale(size);
    }

    private void ClampScale(double size) => _scale = Math.Clamp(_scale, Math.Min(Bounds.Width, Bounds.Height) / (size * 1.6), 4);

    public void ZoomBy(double factor, Point? around = null)
    {
        if (Host is not { } host) return;
        var p = around ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var (wx, wy) = ToWorld(p);
        _scale *= factor;
        ClampScale(host.MapInfo.SizeInMeters > 0 ? host.MapInfo.SizeInMeters : 10000);
        // Le point sous le curseur reste en place.
        _cx = wx - (p.X - Bounds.Width / 2) / _scale;
        _cy = wy - (Bounds.Height / 2 - p.Y) / _scale;
        InvalidateVisual();
    }

    // ===== Saisie =====

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        ZoomBy(e.Delta.Y > 0 ? 1.25 : 0.8, e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var host = Host;
        if (host is null) return;
        var point = e.GetCurrentPoint(this);
        var p = point.Position;
        _dragged = false;
        if (point.Properties.IsLeftButtonPressed)
        {
            var hit = HitMarker(p);
            if (host.Tool == "select" && hit is not null)
            {
                host.Select(hit.Id);
                if (host.CanEdit) _dragId = hit.Id;
                e.Pointer.Capture(this);
                e.Handled = true;
                return;
            }
            if (host.Tool != "select")
            {
                var (x, y) = ToWorld(p);
                host.MapClick(x, y, e.ClickCount >= 2);
                e.Handled = true;
                return;
            }
        }
        _panFrom = p;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        _pointer = p;
        _hasPointer = true;
        if (_dragId is not null && Host is { } host)
        {
            var (x, y) = ToWorld(p);
            host.MoveMarker(_dragId, x, y, false);
            _dragged = true;
        }
        else if (_panFrom is { } from)
        {
            _cx -= (p.X - from.X) / _scale;
            _cy += (p.Y - from.Y) / _scale;
            _panFrom = p;
            _dragged = true;
        }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragId is not null && Host is { } host && _dragged)
        {
            var (x, y) = ToWorld(e.GetPosition(this));
            host.MoveMarker(_dragId, x, y, true);
        }
        else if (_panFrom is not null && !_dragged && Host is { Tool: "select" } h)
        {
            h.Select(null);
        }
        _dragId = null;
        _panFrom = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hasPointer = false;
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Host is not { } host) return;
        switch (e.Key)
        {
            case Key.Escape: host.CancelDraft(); e.Handled = true; break;
            case Key.Enter: host.FinishLine(); e.Handled = true; break;
            case Key.Add or Key.OemPlus: ZoomBy(1.25); e.Handled = true; break;
            case Key.Subtract or Key.OemMinus: ZoomBy(0.8); e.Handled = true; break;
        }
    }

    private OperaMarker? HitMarker(Point p)
    {
        if (Host?.Order is not { } order) return null;
        OperaMarker? best = null;
        var bestDistance = 16.0;
        foreach (var m in order.Markers)
        {
            var s = ToScreen(m.X, m.Y);
            var d = Math.Sqrt(Math.Pow(s.X - p.X, 2) + Math.Pow(s.Y - p.Y, 2));
            if (d < bestDistance) { best = m; bestDistance = d; }
        }
        return best;
    }

    // ===== Dessin =====

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(new SolidColorBrush(Color.Parse("#C9D3DD")), bounds);
        if (Host is not { } host) return;
        var info = host.MapInfo;
        var size = info.SizeInMeters > 0 ? info.SizeInMeters : OperaMaps.Find(host.Order?.MapId).WorldSize;
        var key = $"{host.Order?.Id}|{host.Order?.MapId}|{info.HasTiles}|{(int)Bounds.Width}";
        if (_fittedKey != key && Bounds.Width > 10)
        {
            _fittedKey = key;
            FitView();
        }

        // Terrain.
        var tl = ToScreen(0, size);
        var br = ToScreen(size, 0);
        var terrain = new Rect(tl, br);
        context.FillRectangle(new SolidColorBrush(Color.Parse("#EAE6D8")), terrain);
        if (info.HasTiles) DrawTiles(context, info);
        DrawGrid(context, size, terrain);
        context.DrawRectangle(null, new Pen(new SolidColorBrush(Color.Parse("#6B7280")), 1.2), terrain);

        if (host.Order is { } order)
        {
            foreach (var line in order.Lines) DrawLine(context, line.Kind, line.Points, line.Label, false);
            if (host.DraftLine.Count > 0)
            {
                var pts = host.DraftLine.ToList();
                if (_hasPointer) { var (x, y) = ToWorld(_pointer); pts.Add(new OperaPoint(x, y)); }
                DrawLine(context, host.Tool == OperaKinds.Zone ? OperaKinds.Zone : OperaKinds.Itineraire, pts, string.Empty, true);
            }
            foreach (var m in order.Markers.OrderBy(m => m.Id == host.SelectedId)) DrawMarker(context, m, m.Id == host.SelectedId);
        }

        DrawScale(context);
        if (_hasPointer)
        {
            var (x, y) = ToWorld(_pointer);
            var text = Text($"Grille {OperaMaps.Grid(x, y)}", 11, Brushes.White, true);
            var box = new Rect(Bounds.Width - text.Width - 18, Bounds.Height - text.Height - 14, text.Width + 12, text.Height + 6);
            context.FillRectangle(new SolidColorBrush(Color.Parse("#CC0B2A66")), box, 3);
            context.DrawText(text, new Point(box.X + 6, box.Y + 3));
        }
    }

    private static FormattedText Text(string s, double size, IBrush brush, bool bold = false)
        => new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, bold ? Bold : Font, size, brush);

    private void DrawTiles(DrawingContext context, OperaMapInfo info)
    {
        // Zoom des tuiles : le plus proche de l'échelle affichée (pixels par mètre = FactorX × 2^z).
        var z = (int)Math.Clamp(Math.Ceiling(Math.Log2(_scale / info.FactorX)), info.MinZoom, info.MaxZoom);
        var scaleZ = Math.Pow(2, z);
        var tileMeters = info.TileSize / (info.FactorX * scaleZ);
        var (wx0, wy1) = ToWorld(new Point(0, 0));
        var (wx1, wy0) = ToWorld(new Point(Bounds.Width, Bounds.Height));
        var x0 = (int)Math.Floor(info.FactorX * wx0 * scaleZ / info.TileSize);
        var x1 = (int)Math.Floor(info.FactorX * wx1 * scaleZ / info.TileSize);
        var y0 = (int)Math.Floor((info.TileSize - info.FactorY * wy1) * scaleZ / info.TileSize);
        var y1 = (int)Math.Floor((info.TileSize - info.FactorY * wy0) * scaleZ / info.TileSize);
        var max = (int)scaleZ;
        for (var tx = Math.Max(0, x0); tx <= Math.Min(max, x1); tx++)
        for (var ty = Math.Max(0, y0); ty <= Math.Min(max, y1); ty++)
        {
            var bitmap = Tile(info, z, tx, ty);
            if (bitmap is null) continue;
            // Coin haut-gauche de la tuile en mètres.
            var mx = tx * tileMeters;
            var my = (info.TileSize - ty * info.TileSize / scaleZ) / info.FactorY;
            var a = ToScreen(mx, my);
            var dest = new Rect(a.X, a.Y, tileMeters * _scale + 0.6, info.TileSize / (scaleZ * info.FactorY) * _scale + 0.6);
            context.DrawImage(bitmap, new Rect(bitmap.Size), dest);
        }
    }

    private Bitmap? Tile(OperaMapInfo info, int z, int x, int y)
    {
        var key = $"{info.Id}/{z}/{x}/{y}";
        lock (Tiles)
        {
            if (Tiles.TryGetValue(key, out var bitmap)) return bitmap;
            if (!Loading.Add(key)) return null;
        }
        _ = LoadTileAsync(key);
        return null;
    }

    private async Task LoadTileAsync(string key)
    {
        Bitmap? bitmap = null;
        await Downloads.WaitAsync();
        try
        {
            if (ArgosSession.Current is { } session)
            {
                var bytes = await session.Api.GetBytesAsync("api/opera/maps/" + key);
                using var stream = new MemoryStream(bytes);
                bitmap = new Bitmap(stream);
            }
        }
        catch
        {
            bitmap = null;
        }
        finally
        {
            Downloads.Release();
        }
        lock (Tiles)
        {
            Tiles[key] = bitmap;
            Loading.Remove(key);
        }
        Dispatcher.UIThread.Post(InvalidateVisual);
    }

    /// <summary>Tuiles encore en cours de téléchargement (pour le rendu du PDF).</summary>
    public static bool TilesPending { get { lock (Tiles) return Loading.Count > 0; } }

    private void DrawGrid(DrawingContext context, double size, Rect terrain)
    {
        var km = 1000 * _scale;
        var step = km >= 46 ? 1000 : km * 2 >= 46 ? 2000 : 5000;
        var minor = 100 * _scale >= 22 ? 100 : 0;
        var dark = new Pen(new SolidColorBrush(Color.Parse("#66404A5A")), 0.8);
        var light = new Pen(new SolidColorBrush(Color.Parse("#33404A5A")), 0.5);
        var (wx0, wy1) = ToWorld(new Point(0, 0));
        var (wx1, wy0) = ToWorld(new Point(Bounds.Width, Bounds.Height));
        using (context.PushClip(terrain))
        {
            if (minor > 0)
            {
                for (var x = Math.Max(0, Math.Floor(wx0 / minor) * minor); x <= Math.Min(size, wx1); x += minor)
                    context.DrawLine(light, ToScreen(x, wy0), ToScreen(x, wy1));
                for (var y = Math.Max(0, Math.Floor(wy0 / minor) * minor); y <= Math.Min(size, wy1); y += minor)
                    context.DrawLine(light, ToScreen(wx0, y), ToScreen(wx1, y));
            }
            for (var x = Math.Max(0, Math.Floor(wx0 / step) * step); x <= Math.Min(size, wx1); x += step)
                context.DrawLine(dark, ToScreen(x, wy0), ToScreen(x, wy1));
            for (var y = Math.Max(0, Math.Floor(wy0 / step) * step); y <= Math.Min(size, wy1); y += step)
                context.DrawLine(dark, ToScreen(wx0, y), ToScreen(wx1, y));
        }
        // Numéros de grille sur les bords (en centaines de mètres, comme sur la carte ARMA).
        var label = new SolidColorBrush(Color.Parse("#1F2937"));
        var back = new SolidColorBrush(Color.Parse("#D9FFFFFF"));
        for (var x = Math.Max(0, Math.Floor(wx0 / step) * step); x <= Math.Min(size, wx1); x += step)
        {
            var t = Text(((int)(x / 100)).ToString("000"), 9.5, label, true);
            var s = ToScreen(x, 0);
            var top = Math.Max(2, Math.Min(Bounds.Height - 16, terrain.Top + 2));
            context.FillRectangle(back, new Rect(s.X + 2, top, t.Width + 4, t.Height));
            context.DrawText(t, new Point(s.X + 4, top));
        }
        for (var y = Math.Max(0, Math.Floor(wy0 / step) * step); y <= Math.Min(size, wy1); y += step)
        {
            var t = Text(((int)(y / 100)).ToString("000"), 9.5, label, true);
            var s = ToScreen(0, y);
            var left = Math.Max(2, Math.Min(Bounds.Width - 30, terrain.Left + 2));
            if (s.Y - t.Height < Math.Max(2, terrain.Top) + 16) continue;   // évite le coin des numéros horizontaux
            context.FillRectangle(back, new Rect(left, s.Y - t.Height - 1, t.Width + 4, t.Height));
            context.DrawText(t, new Point(left + 2, s.Y - t.Height - 1));
        }
    }

    private void DrawScale(DrawingContext context)
    {
        var meters = new[] { 50, 100, 200, 250, 500, 1000, 2000, 5000, 10000 }.LastOrDefault(m => m * _scale <= 160, 50);
        var w = meters * _scale;
        var x = 14.0;
        var y = Bounds.Height - 20;
        context.FillRectangle(new SolidColorBrush(Color.Parse("#D9FFFFFF")), new Rect(x - 6, y - 18, w + 12, 26), 3);
        var pen = new Pen(Brushes.Black, 2);
        context.DrawLine(pen, new Point(x, y), new Point(x + w, y));
        context.DrawLine(pen, new Point(x, y - 5), new Point(x, y + 3));
        context.DrawLine(pen, new Point(x + w, y - 5), new Point(x + w, y + 3));
        context.DrawText(Text(meters >= 1000 ? $"{meters / 1000} km" : $"{meters} m", 10, Brushes.Black, true), new Point(x, y - 17));
    }

    private void DrawLine(DrawingContext context, string kind, IReadOnlyList<OperaPoint> points, string label, bool draft)
    {
        if (points.Count == 0) return;
        var zone = kind == OperaKinds.Zone;
        var color = Color.Parse(zone ? "#B3261E" : "#0B4FA8");
        var pen = new Pen(new SolidColorBrush(color), zone ? 2 : 3, draft || zone ? new DashStyle([4, 3], 0) : null, PenLineCap.Round, PenLineJoin.Round);
        var screen = points.Select(p => ToScreen(p.X, p.Y)).ToList();
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(screen[0], zone);
            foreach (var p in screen.Skip(1)) g.LineTo(p);
            g.EndFigure(zone && screen.Count > 2);
        }
        context.DrawGeometry(zone ? new SolidColorBrush(color, 0.14) : null, pen, geometry);
        if (!zone && screen.Count >= 2)
        {
            // Flèche à l'arrivée.
            var a = screen[^2];
            var b = screen[^1];
            var angle = Math.Atan2(b.Y - a.Y, b.X - a.X);
            var head = new StreamGeometry();
            using (var g = head.Open())
            {
                g.BeginFigure(b, true);
                g.LineTo(new Point(b.X - 12 * Math.Cos(angle - 0.45), b.Y - 12 * Math.Sin(angle - 0.45)));
                g.LineTo(new Point(b.X - 12 * Math.Cos(angle + 0.45), b.Y - 12 * Math.Sin(angle + 0.45)));
                g.EndFigure(true);
            }
            context.DrawGeometry(new SolidColorBrush(color), null, head);
        }
        foreach (var p in draft ? screen : []) context.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(color), 1.5), p, 3.5, 3.5);
        if (label.Length > 0)
        {
            var anchor = zone ? new Point(screen.Average(p => p.X), screen.Average(p => p.Y)) : screen[0];
            var t = Text(label, 10.5, new SolidColorBrush(color), true);
            context.FillRectangle(new SolidColorBrush(Color.Parse("#E6FFFFFF")), new Rect(anchor.X - t.Width / 2 - 3, anchor.Y - t.Height - 6, t.Width + 6, t.Height + 2), 2);
            context.DrawText(t, new Point(anchor.X - t.Width / 2, anchor.Y - t.Height - 5));
        }
    }

    private void DrawMarker(DrawingContext context, OperaMarker m, bool selected)
    {
        var c = ToScreen(m.X, m.Y);
        var status = Color.Parse(OperaAppViewModel.StatusColor(m.Status));
        var label = string.IsNullOrWhiteSpace(m.Label) ? m.Kind : m.Label;
        if (selected) context.DrawEllipse(new SolidColorBrush(Color.Parse("#550063B1")), new Pen(new SolidColorBrush(Color.Parse("#0063B1")), 1.5), c, 20, 20);
        double below = 12;
        switch (m.Kind)
        {
            case OperaKinds.Unite:
            {
                // Symbole d'unité amie (cadre bleu, croix d'infanterie), liseré de la couleur du statut.
                var r = new Rect(c.X - 14, c.Y - 9, 28, 18);
                context.FillRectangle(new SolidColorBrush(Color.Parse("#A8C8F0")), r);
                var frame = new Pen(new SolidColorBrush(Color.Parse("#0B2A66")), 1.6);
                context.DrawRectangle(null, frame, r);
                context.DrawLine(frame, r.TopLeft, r.BottomRight);
                context.DrawLine(frame, r.TopRight, r.BottomLeft);
                context.DrawRectangle(null, new Pen(new SolidColorBrush(status), 2.5), r.Inflate(2.5));
                below = 14;
                break;
            }
            case OperaKinds.Objectif:
            {
                var reached = m.Status == OperaEtats.Atteint;
                var col = reached ? Color.Parse("#2E7D32") : Color.Parse("#B3261E");
                context.DrawEllipse(new SolidColorBrush(col, reached ? 0.85 : 0.12), new Pen(new SolidColorBrush(col), 2.2), c, 11, 11);
                var t = Text(reached ? "✓" : "OBJ", reached ? 12 : 8, reached ? Brushes.White : new SolidColorBrush(col), true);
                context.DrawText(t, new Point(c.X - t.Width / 2, c.Y - t.Height / 2));
                below = 14;
                break;
            }
            case OperaKinds.Point:
            {
                var g = new StreamGeometry();
                using (var o = g.Open())
                {
                    o.BeginFigure(new Point(c.X, c.Y - 9), true);
                    o.LineTo(new Point(c.X + 9, c.Y));
                    o.LineTo(new Point(c.X, c.Y + 9));
                    o.LineTo(new Point(c.X - 9, c.Y));
                    o.EndFigure(true);
                }
                context.DrawGeometry(new SolidColorBrush(Color.Parse("#F2C230")), new Pen(new SolidColorBrush(Color.Parse("#6B4E00")), 1.4), g);
                break;
            }
            default:
            {
                // Annotation : étiquette blanche avec pointe.
                var t = Text(label, 11, Brushes.Black);
                var box = new Rect(c.X - t.Width / 2 - 6, c.Y - t.Height - 14, Math.Min(260, t.Width + 12), t.Height + 6);
                context.FillRectangle(Brushes.White, box, 3);
                context.DrawRectangle(null, new Pen(new SolidColorBrush(Color.Parse("#7A869A")), 1), box, 3);
                context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#7A869A")), 1.2), new Point(c.X, box.Bottom), c);
                context.DrawEllipse(new SolidColorBrush(Color.Parse("#7A869A")), null, c, 2.5, 2.5);
                context.DrawText(t, new Point(box.X + 6, box.Y + 3));
                return;
            }
        }
        var text = Text(label, 10.5, new SolidColorBrush(Color.Parse("#111827")), true);
        var lb = new Rect(c.X - text.Width / 2 - 3, c.Y + below, text.Width + 6, text.Height + 1);
        context.FillRectangle(new SolidColorBrush(Color.Parse("#E6FFFFFF")), lb, 2);
        context.DrawText(text, new Point(lb.X + 3, lb.Y));
    }

    // ===== Rendu pour le PDF =====

    /// <summary>Dessine la carte de l'ordre hors écran (cadrée sur les repères) et renvoie ses pixels RVB.</summary>
    public static async Task<PdfImage?> RenderAsync(IOperaMapHost host, int width = 880, int height = 600)
    {
        var size = new Size(width, height);
        var dpi = new Vector(96, 96);
        var control = new OperaMapControl { Host = new FixedHost(host), Width = size.Width, Height = size.Height };
        control.Measure(size);
        control.Arrange(new Rect(size));
        control.Fit();
        // Premier passage : demande des tuiles visibles, puis attente (10 s au plus).
        using (var warm = new RenderTargetBitmap(new PixelSize(width, height), dpi)) warm.Render(control);
        for (var i = 0; i < 100 && TilesPending; i++) await Task.Delay(100);
        using var bitmap = new RenderTargetBitmap(new PixelSize(width, height), dpi);
        bitmap.Render(control);
        var stride = width * 4;
        var buffer = new byte[stride * height];
        var native = System.Runtime.InteropServices.Marshal.AllocHGlobal(buffer.Length);
        try
        {
            bitmap.CopyPixels(new PixelRect(0, 0, width, height), native, buffer.Length, stride);
            System.Runtime.InteropServices.Marshal.Copy(native, buffer, 0, buffer.Length);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(native);
        }
        var rgb = new byte[width * height * 3];
        var bgra = bitmap.Format != PixelFormats.Rgba8888;
        for (int i = 0, j = 0; i < buffer.Length; i += 4, j += 3)
        {
            // Pixels prémultipliés : composés sur fond blanc.
            var a = buffer[i + 3];
            byte r = bgra ? buffer[i + 2] : buffer[i], g = buffer[i + 1], b = bgra ? buffer[i] : buffer[i + 2];
            rgb[j] = (byte)(r + 255 - a);
            rgb[j + 1] = (byte)(g + 255 - a);
            rgb[j + 2] = (byte)(b + 255 - a);
        }
        return new PdfImage(rgb, width, height);
    }

    /// <summary>Hôte figé pour le rendu hors écran : pas de sélection, pas de tracé en cours.</summary>
    private sealed class FixedHost(IOperaMapHost source) : IOperaMapHost
    {
        public MissionOrder? Order => source.Order;
        public OperaMapInfo MapInfo => source.MapInfo;
        public string Tool => "select";
        public string? SelectedId => null;
        public bool CanEdit => false;
        public IReadOnlyList<OperaPoint> DraftLine => [];
        public void MapClick(double x, double y, bool doubleClick) { }
        public void Select(string? id) { }
        public void MoveMarker(string id, double x, double y, bool finished) { }
        public void FinishLine() { }
        public void CancelDraft() { }
        public event Action? Redraw { add { } remove { } }
    }
}
