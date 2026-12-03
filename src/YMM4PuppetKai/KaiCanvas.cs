using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Vector = System.Windows.Vector;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PuppetKai.Core;
using YukkuriMovieMaker.Controls;

namespace YMM4PuppetKai;

internal enum KaiTab { Pin, Bone }

/// <summary>編集キャンバスに出す入力画像（このエフェクトの手前まで）と、その輪郭。</summary>
internal sealed record KaiImage(BitmapSource Image, Rect Bounds, AlphaOutline? Outline);

/// <summary>
/// 編集キャンバス（元の仕様書 6章・この仕様書 9章）。座標はすべてアイテムのローカル座標（画像の中心付近が原点）。
/// 選択・追加・削除などの編集は <see cref="KaiEditor"/> に任せ、ここでは表示と当たり判定とドラッグを受け持つ。
/// </summary>
internal sealed class KaiCanvas : FrameworkElement
{
    static readonly Color PinColor = Color.FromRgb(52, 132, 246);
    static readonly Color BoneColor = Color.FromRgb(245, 158, 11);
    static readonly Color OutlineColor = Color.FromRgb(34, 197, 94);
    static readonly Color CutColor = Color.FromRgb(239, 68, 68);
    static readonly Color RegionColor = Color.FromRgb(168, 85, 247); // 重なりの領域（ピンの青・切れ込みの赤・輪郭の緑と区別する紫）
    const double DisabledOpacity = 110 / 255.0;
    const double InactiveLayerOpacity = 0.4;

    const double PinRadius = 5, BoneRadius = 6.5, CutEndRadius = 5, HoverBonus = 2, RingGap = 3.5;
    const double PointHitRadius = 10, LineHitRadius = 6, LineEndSkip = 0.05;
    const double MinZoom = 0.25, MaxZoom = 16, ZoomStep = 1.2;
    const double DragThreshold = 2, PanThreshold = 3;
    public static double ScrollBarSize => SystemParameters.VerticalScrollBarWidth;

    static readonly Brush PinBrush = Frozen(new SolidColorBrush(PinColor));
    static readonly Brush BoneBrush = Frozen(new SolidColorBrush(BoneColor));
    static readonly Brush CutBrush = Frozen(new SolidColorBrush(CutColor));
    static readonly Brush GhostBrush = Frozen(new SolidColorBrush(Color.FromArgb(176, 245, 158, 11)));
    static readonly Pen WhitePen = Frozen(new Pen(Brushes.White, 1.5));
    static readonly Pen HaloPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(128, 0, 0, 0)), 3.5));
    static readonly Pen PinRingPen = Frozen(new Pen(new SolidColorBrush(PinColor), 2));
    static readonly Pen BoneRingPen = Frozen(new Pen(new SolidColorBrush(BoneColor), 2));
    static readonly Pen CutRingPen = Frozen(new Pen(new SolidColorBrush(CutColor), 2));
    static readonly Pen BoneLinePen = Frozen(new Pen(new SolidColorBrush(BoneColor), 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    static readonly Pen BoneLineHoverPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(253, 196, 104)), 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    static readonly Pen BindPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(200, 245, 158, 11)), 1.5) { DashStyle = new DashStyle(new double[] { 2, 2 }, 0) });
    static readonly Pen CutLinePen = Frozen(new Pen(new SolidColorBrush(CutColor), 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    static readonly Pen CutEdgePen = Frozen(new Pen(Brushes.White, 4.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    static readonly Pen ArrowPen = Frozen(new Pen(Brushes.White, 1));
    static readonly Brush RegionBrush = Frozen(new SolidColorBrush(RegionColor));
    static readonly Brush RegionFillBrush = Frozen(new SolidColorBrush(Color.FromArgb(70, 168, 85, 247)));          // 選んでいない領域の塗り（v1.1.1 から）
    static readonly Brush RegionSelectedFillBrush = Frozen(new SolidColorBrush(Color.FromArgb(140, 168, 85, 247))); // 選んだ領域の塗り（濃さ 2 倍）
    static readonly Pen RegionLinePen = Frozen(new Pen(new SolidColorBrush(RegionColor), 2) { LineJoin = PenLineJoin.Round });
    static readonly Pen RegionEdgePen = Frozen(new Pen(Brushes.White, 4) { LineJoin = PenLineJoin.Round });
    static readonly Pen RegionRingPen = Frozen(new Pen(new SolidColorBrush(RegionColor), 2));
    static readonly Pen RegionPreviewPen = Frozen(new Pen(new SolidColorBrush(RegionColor), 2));
    static readonly Pen RegionClosePen = Frozen(new Pen(new SolidColorBrush(RegionColor), 1) { DashStyle = DashStyles.Dash });
    const double RegionPointRadius = 4.5;

    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    enum HitKind { None, Pin, Bone, CutPoint, CutLine, BoneLine, RegionPoint, RegionLine }

    /// <summary>Index：CutLine・RegionLine のときの線分の番号（点 Index と次の点の間。領域の最後の線は最初の点へ戻る）。</summary>
    readonly record struct Hit(HitKind Kind, object? Model, Point Local, int Index = 0);

    /// <summary>Content はスクロールできる範囲（余白込み）、RawContent は余白を足す前の範囲（画像と点を囲む四角）。</summary>
    readonly record struct View(double Scale, Point Origin, Rect Content, Rect RawContent, double ViewportW, double ViewportH,
        double ExtentW, double ExtentH, bool NeedH, bool NeedV)
    {
        public Point ToDisplay(double x, double y) => new(Origin.X + x * Scale, Origin.Y + y * Scale);
        public Point ToDisplay(Point p) => ToDisplay(p.X, p.Y);
        public Point ToLocal(Point d) => new((d.X - Origin.X) / Scale, (d.Y - Origin.Y) / Scale);
        public double MaxX => Math.Max(0, ExtentW - ViewportW);
        public double MaxY => Math.Max(0, ExtentH - ViewportH);
    }

    readonly KaiEditor host;
    readonly CheckerBackground checker;
    KaiImage? image;
    Geometry? outlineGeometry;
    string? status = "画像を読み込んでいます…";

    double zoom = 1, offsetX, offsetY;
    bool resetPending = true;

    // ドラッグ（左ボタン）
    object? dragModel;
    Vector dragGrab;
    Point dragStart;
    bool dragMoved;
    Rect? frozenContent;

    // 移動（中ボタン）
    bool panning, panMoved;
    Point panLast;

    // ホバー
    object? hoverModel;
    Point? hoverCutGhost;
    Point? hoverRegionGhost;
    Point? drawCursor; // 領域を描いている途中のカーソル（ローカル座標）
    Point? hoverGhost;
    KaiBone? hoverLine;

    bool viewChangedQueued;

    /// <summary>拡大率・表示位置・スクロールできる範囲が変わった（スクロールバーの更新用）。</summary>
    public event EventHandler? ViewChanged;

    public KaiCanvas(KaiEditor host)
    {
        this.host = host;
        checker = new CheckerBackground(this);
        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;
        SnapsToDevicePixels = true;
    }

    public KaiImage? Image => image;

    public void SetImage(KaiImage? img, string? statusText)
    {
        bool sizeChanged = image == null || img == null || image.Bounds != img.Bounds;
        image = img;
        status = img == null ? statusText : null;
        outlineGeometry = img?.Outline is { } o ? BuildOutlineGeometry(o) : null;
        if (sizeChanged) resetPending = true;
        Refresh();
    }

    public void SetStatus(string? text)
    {
        if (image != null) return;
        status = text;
        InvalidateVisual();
    }

    /// <summary>モデルが変わったときなどに呼ぶ（描き直してスクロールの範囲も更新する）。</summary>
    public void Refresh()
    {
        InvalidateVisual();
        if (viewChangedQueued) return;
        viewChangedQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            viewChangedQueued = false;
            ApplyPendingReset();
            ViewChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>領域を描く状態に入った・やめた・点を置いた。</summary>
    public void DrawingChanged()
    {
        if (host.Drawer == null) drawCursor = null;
        Cursor = host.Drawer == null ? null : Cursors.Cross;
        ClearHover();
        Refresh();
    }

    public void ResetView()
    {
        zoom = 1;
        resetPending = true;
        Refresh();
    }

    public void SetOffset(double? x, double? y)
    {
        if (x is double vx) offsetX = vx;
        if (y is double vy) offsetY = vy;
        InvalidateVisual();
    }

    /// <summary>スクロールバーに渡す値。</summary>
    public (double MaxX, double MaxY, double ViewportW, double ViewportH, double X, double Y, bool NeedH, bool NeedV) ScrollInfo()
    {
        var v = GetView();
        if (v is not View view) return (0, 0, 0, 0, 0, 0, false, false);
        return (view.MaxX, view.MaxY, view.ViewportW, view.ViewportH, offsetX, offsetY, view.NeedH, view.NeedV);
    }

    void ApplyPendingReset()
    {
        if (!resetPending) return;
        if (GetView() is not View v) return;
        resetPending = false;
        var img = ImageRect();
        double padX = Math.Max(0, (v.ViewportW - v.ExtentW) / 2), padY = Math.Max(0, (v.ViewportH - v.ExtentH) / 2);
        offsetX = Math.Clamp(padX + (img.X + img.Width / 2 - v.Content.Left) * v.Scale - v.ViewportW / 2, 0, v.MaxX);
        offsetY = Math.Clamp(padY + (img.Y + img.Height / 2 - v.Content.Top) * v.Scale - v.ViewportH / 2, 0, v.MaxY);
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Refresh();
    }

    // ───────────── 表示の範囲 ─────────────

    Rect ImageRect()
    {
        if (image != null && image.Bounds.Width > 0 && image.Bounds.Height > 0) return image.Bounds;
        return new Rect(-320, -180, 640, 360); // 画像が無いとき（読み込み中・失敗）の仮の範囲
    }

    Rect ContentRect()
    {
        if (frozenContent is Rect f) return f;
        var r = ImageRect();
        var eff = host.KaiEffect;
        if (eff == null) return r;
        foreach (var p in eff.Pins) r.Union(new Point(p.RestX, p.RestY));
        foreach (var b in eff.Bones) r.Union(new Point(b.JointX, b.JointY));
        foreach (var c in eff.Cuts) foreach (var p in c.Points) r.Union(new Point(p.X, p.Y));
        foreach (var g in eff.Regions) foreach (var p in g.Points) r.Union(new Point(p.X, p.Y));
        if (host.Drawer is { } d) foreach (var p in d.Points) r.Union(new Point(p.X, p.Y));
        return r;
    }

    View? GetView()
    {
        double w = ActualWidth, h = ActualHeight;
        if (!(w > 1) || !(h > 1)) return null;
        var img = ImageRect();
        double fit = Math.Min(w / img.Width, h / img.Height);
        if (!(fit > 0) || !double.IsFinite(fit)) return null;
        double s = fit * zoom;
        var content = ContentRect();
        double ew = content.Width * s, eh = content.Height * s;
        double sb = ScrollBarSize;
        bool needV = eh > h + 0.5, needH = ew > w + 0.5;
        if (needV && !needH) needH = ew > w - sb + 0.5;
        if (needH && !needV) needV = eh > h - sb + 0.5;
        double vw = w - (needV ? sb : 0), vh = h - (needH ? sb : 0);
        // 拡大してはみ出す向きだけ、表示範囲の半分の余白を足す（画像の端をキャンバスの真ん中まで動かせる。領域切り抜きと同じ。v1.1.0）。
        // はみ出していないとき（全体が見えている大きさ）は余白を足さないので、余白のためにバーが出ることはない。
        var raw = content;
        if (needH)
        {
            double m = vw / 2 / s;
            content = new Rect(content.X - m, content.Y, content.Width + 2 * m, content.Height);
            ew = content.Width * s;
        }
        if (needV)
        {
            double m = vh / 2 / s;
            content = new Rect(content.X, content.Y - m, content.Width, content.Height + 2 * m);
            eh = content.Height * s;
        }
        offsetX = Math.Clamp(offsetX, 0, Math.Max(0, ew - vw));
        offsetY = Math.Clamp(offsetY, 0, Math.Max(0, eh - vh));
        double padX = Math.Max(0, (vw - ew) / 2), padY = Math.Max(0, (vh - eh) / 2);
        var origin = new Point(padX - offsetX - content.Left * s, padY - offsetY - content.Top * s);
        return new View(s, origin, content, raw, vw, vh, ew, eh, needH, needV);
    }

    static Geometry BuildOutlineGeometry(AlphaOutline o)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            foreach (var loop in o.Loops)
            {
                if (loop.Length < 2) continue;
                ctx.BeginFigure(new Point(loop[0].X, loop[0].Y), false, true);
                var pts = new List<Point>(loop.Length - 1);
                for (int i = 1; i < loop.Length; i++) pts.Add(new Point(loop[i].X, loop[i].Y));
                ctx.PolyLineTo(pts, true, false);
            }
        }
        g.Freeze();
        return g;
    }

    bool IsOpenEnd(double x, double y)
    {
        var o = image?.Outline;
        return o != null && !o.Contains(new Vector2((float)x, (float)y));
    }

    // ───────────── 描画 ─────────────

    protected override void OnRender(DrawingContext dc)
    {
        var all = new Rect(RenderSize);
        dc.DrawRectangle(checker.GetBrush(), null, all);
        if (GetView() is not View v) return;
        var eff = host.KaiEffect;

        var img = ImageRect();
        if (image != null)
            dc.DrawImage(image.Image, new Rect(v.ToDisplay(img.TopLeft), new Size(img.Width * v.Scale, img.Height * v.Scale)));
        else
        {
            var frame = new Rect(v.ToDisplay(img.TopLeft), new Size(img.Width * v.Scale, img.Height * v.Scale));
            dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(80, 128, 128, 128)), 1) { DashStyle = DashStyles.Dash }, frame);
            if (!string.IsNullOrEmpty(status)) DrawText(dc, status, all);
        }

        if (outlineGeometry != null)
        {
            dc.PushTransform(new MatrixTransform(v.Scale, 0, 0, v.Scale, v.Origin.X, v.Origin.Y));
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(OutlineColor), 1 / v.Scale), outlineGeometry);
            dc.Pop();
        }

        if (eff == null) return;
        DrawRegions(dc, v, eff);
        if (host.Tab == KaiTab.Bone)
        {
            DrawPins(dc, v, eff);
            DrawBones(dc, v, eff, true);
        }
        else
        {
            dc.PushOpacity(InactiveLayerOpacity);
            DrawBones(dc, v, eff, false);
            dc.Pop();
            DrawPins(dc, v, eff);
        }
        DrawCuts(dc, v, eff);
        DrawDrawing(dc, v);
        if (host.Drawer != null) DrawHint(dc, "クリックで点を置きます。最初の点のクリックかダブルクリックで閉じます（右クリック・Esc でやめる）", all);
    }

    /// <summary>描いている途中の説明（左上の黒い帯）。</summary>
    void DrawHint(DrawingContext dc, string text, Rect area)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(SystemFonts.MessageFontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxTextWidth = Math.Max(10, area.Width - 100) };
        var box = new Rect(area.X + 4, area.Y + 4, ft.WidthIncludingTrailingWhitespace + 12, ft.Height + 6);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), null, box, 3, 3);
        dc.DrawText(ft, new Point(box.X + 6, box.Y + 3));
    }

    /// <summary>重なりの領域。すべての領域を薄く塗り、選んでいる領域はその 2 倍の濃さで塗る（v1.1.1。ユーザーの指定）。線と点もすべての領域に出す。</summary>
    void DrawRegions(DrawingContext dc, View v, PuppetKaiEffect eff)
    {
        var selRegion = host.SelectedRegion;
        var selPoint = host.Drawer == null ? host.Selection as KaiRegionPoint : null;
        foreach (var region in eff.Regions)
        {
            var pts = region.Points;
            if (pts.Count == 0) continue;
            bool selected = ReferenceEquals(region, selRegion);
            if (!region.IsEnabled) dc.PushOpacity(DisabledOpacity);
            if (pts.Count >= 2)
            {
                var g = new StreamGeometry { FillRule = FillRule.Nonzero };
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(v.ToDisplay(pts[0].X, pts[0].Y), true, true);
                    var rest = new List<Point>(pts.Count - 1);
                    for (int i = 1; i < pts.Count; i++) rest.Add(v.ToDisplay(pts[i].X, pts[i].Y));
                    ctx.PolyLineTo(rest, true, true);
                }
                g.Freeze();
                dc.DrawGeometry(selected ? RegionSelectedFillBrush : RegionFillBrush, null, g);
                dc.DrawGeometry(null, RegionEdgePen, g);
                dc.DrawGeometry(null, RegionLinePen, g);
            }
            foreach (var p in pts)
                DrawRegionPoint(dc, v.ToDisplay(p.X, p.Y), ReferenceEquals(hoverModel, p), ReferenceEquals(p, selPoint));
            if (!region.IsEnabled) dc.Pop();
        }
        if (hoverRegionGhost is Point gp)
        {
            dc.PushOpacity(0.7);
            dc.DrawEllipse(RegionBrush, WhitePen, gp, RegionPointRadius - 1, RegionPointRadius - 1);
            dc.Pop();
        }
    }

    static void DrawRegionPoint(DrawingContext dc, Point c, bool hover, bool selected, double extra = 0)
    {
        double r = (hover ? RegionPointRadius + HoverBonus : RegionPointRadius) + extra;
        if (selected) dc.DrawEllipse(null, RegionRingPen, c, r + RingGap + 1, r + RingGap + 1);
        dc.DrawEllipse(null, HaloPen, c, r, r);
        dc.DrawEllipse(RegionBrush, WhitePen, c, r, r);
    }

    /// <summary>描いている途中の点と線、次の点までの線（半透明）と、閉じる線（点線）。</summary>
    void DrawDrawing(DrawingContext dc, View v)
    {
        var d = host.Drawer;
        if (d == null || d.Points.Count == 0) return;
        var pts = d.Points;
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            var a = v.ToDisplay(pts[i].X, pts[i].Y);
            var b = v.ToDisplay(pts[i + 1].X, pts[i + 1].Y);
            dc.DrawLine(RegionEdgePen, a, b);
            dc.DrawLine(RegionLinePen, a, b);
        }
        bool overFirst = false;
        if (drawCursor is Point cur)
        {
            var last = v.ToDisplay(pts[^1].X, pts[^1].Y);
            var cd = v.ToDisplay(cur);
            var first = v.ToDisplay(pts[0].X, pts[0].Y);
            overFirst = pts.Count >= RegionDrawer.MinPoints && (cd - first).Length <= PointHitRadius;
            var target = overFirst ? first : cd;
            dc.PushOpacity(0.6);
            dc.DrawLine(RegionPreviewPen, last, target);
            if (!overFirst && pts.Count >= 2) dc.DrawLine(RegionClosePen, target, first);
            dc.Pop();
        }
        for (int i = 0; i < pts.Count; i++)
            DrawRegionPoint(dc, v.ToDisplay(pts[i].X, pts[i].Y), false, false, i == 0 && overFirst ? 3 : 0);
    }

    void DrawText(DrawingContext dc, string text, Rect area)
    {
        var fg = GetValue(System.Windows.Documents.TextElement.ForegroundProperty) as Brush ?? Brushes.Gray;
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(SystemFonts.MessageFontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            12, fg, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxTextWidth = Math.Max(10, area.Width - 20), TextAlignment = TextAlignment.Center };
        dc.PushOpacity(0.75);
        dc.DrawText(ft, new Point(area.X + 10, area.Y + (area.Height - ft.Height) / 2));
        dc.Pop();
    }

    void DrawPins(DrawingContext dc, View v, PuppetKaiEffect eff)
    {
        var selPin = host.Tab == KaiTab.Pin ? host.Selection as KaiPin : null;
        var selBone = host.Tab == KaiTab.Bone ? host.Selection as KaiBone : null;
        foreach (var pin in eff.Pins)
        {
            var c = v.ToDisplay(pin.RestX, pin.RestY);
            double r = ReferenceEquals(hoverModel, pin) ? PinRadius + HoverBonus : PinRadius;
            if (!pin.IsEnabled) dc.PushOpacity(DisabledOpacity);
            if (ReferenceEquals(pin, selPin)) dc.DrawEllipse(null, PinRingPen, c, r + RingGap, r + RingGap);
            if (selBone != null && pin.BoneId == selBone.Id) dc.DrawEllipse(null, BoneRingPen, c, r + RingGap, r + RingGap);
            dc.DrawEllipse(null, HaloPen, c, r, r);
            dc.DrawEllipse(PinBrush, WhitePen, c, r, r);
            if (!pin.IsEnabled) dc.Pop();
        }
    }

    void DrawBones(DrawingContext dc, View v, PuppetKaiEffect eff, bool active)
    {
        var map = new Dictionary<Guid, KaiBone>();
        foreach (var b in eff.Bones) map.TryAdd(b.Id, b);
        var sel = active ? host.Selection as KaiBone : null;

        // ピンとボーンの紐付け（点線）
        foreach (var pin in eff.Pins)
        {
            if (pin.BoneId == Guid.Empty || !map.TryGetValue(pin.BoneId, out var b)) continue;
            dc.DrawLine(BindPen, v.ToDisplay(pin.RestX, pin.RestY), v.ToDisplay(b.JointX, b.JointY));
        }

        // 親から子への線と矢印
        foreach (var b in eff.Bones)
        {
            if (b.ParentId == Guid.Empty || b.ParentId == b.Id || !map.TryGetValue(b.ParentId, out var parent)) continue;
            var a = v.ToDisplay(parent.JointX, parent.JointY);
            var c = v.ToDisplay(b.JointX, b.JointY);
            bool dim = !b.IsEnabled;
            if (dim) dc.PushOpacity(DisabledOpacity);
            dc.DrawLine(ReferenceEquals(hoverLine, b) ? BoneLineHoverPen : BoneLinePen, a, c);
            var d = c - a;
            if (d.Length > 14)
            {
                d.Normalize();
                var n = new Vector(-d.Y, d.X);
                var mid = a + (c - a) / 2;
                var tip = mid + d * 4;
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(tip, true, true);
                    ctx.LineTo(tip - d * 8 + n * 4.5, true, true);
                    ctx.LineTo(tip - d * 8 - n * 4.5, true, true);
                }
                g.Freeze();
                dc.DrawGeometry(BoneBrush, ArrowPen, g);
            }
            if (dim) dc.Pop();
        }

        // ジョイント（ひし形）
        foreach (var b in eff.Bones)
        {
            var c = v.ToDisplay(b.JointX, b.JointY);
            double r = ReferenceEquals(hoverModel, b) ? BoneRadius + HoverBonus : BoneRadius;
            if (!b.IsEnabled) dc.PushOpacity(DisabledOpacity);
            if (ReferenceEquals(b, sel)) dc.DrawEllipse(null, BoneRingPen, c, r + RingGap + 0.5, r + RingGap + 0.5);
            var g = Diamond(c, r);
            dc.DrawGeometry(null, HaloPen, g);
            dc.DrawGeometry(BoneBrush, WhitePen, g);
            if (!b.IsEnabled) dc.Pop();
        }

        // 線の上でクリックしたときに挿入される位置
        if (active && hoverGhost is Point gp)
        {
            var g = Diamond(gp, BoneRadius - 1);
            dc.DrawGeometry(GhostBrush, WhitePen, g);
        }
    }

    static Geometry Diamond(Point c, double r)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(c.X, c.Y - r), true, true);
            ctx.LineTo(new Point(c.X + r, c.Y), true, true);
            ctx.LineTo(new Point(c.X, c.Y + r), true, true);
            ctx.LineTo(new Point(c.X - r, c.Y), true, true);
        }
        g.Freeze();
        return g;
    }

    void DrawCuts(DrawingContext dc, View v, PuppetKaiEffect eff)
    {
        var selPoint = host.Selection as KaiCutPoint;
        foreach (var cut in eff.Cuts)
        {
            var pts = cut.Points;
            if (pts.Count == 0) continue;
            if (!cut.IsEnabled) dc.PushOpacity(DisabledOpacity);
            if (pts.Count >= 2)
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(v.ToDisplay(pts[0].X, pts[0].Y), false, false);
                    var rest = new List<Point>(pts.Count - 1);
                    for (int i = 1; i < pts.Count; i++) rest.Add(v.ToDisplay(pts[i].X, pts[i].Y));
                    ctx.PolyLineTo(rest, true, true);
                }
                g.Freeze();
                dc.DrawGeometry(null, CutEdgePen, g);
                dc.DrawGeometry(null, CutLinePen, g);
            }
            for (int i = 0; i < pts.Count; i++)
            {
                var p = pts[i];
                bool isEnd = i == 0 || i == pts.Count - 1;
                // 開いた端（輪郭の外）だけ四角。中間点は端と同じ大きさの丸（仕様書 9.2）
                bool square = isEnd && IsOpenEnd(p.X, p.Y);
                DrawCutPoint(dc, v.ToDisplay(p.X, p.Y), square, ReferenceEquals(hoverModel, p), ReferenceEquals(p, selPoint));
            }
            if (!cut.IsEnabled) dc.Pop();
        }
        if (hoverCutGhost is Point gp)
        {
            dc.PushOpacity(0.7);
            dc.DrawEllipse(CutBrush, WhitePen, gp, CutEndRadius - 1, CutEndRadius - 1);
            dc.Pop();
        }
    }

    /// <summary>切れ込みの点。選択の印（赤い輪）は選んでいる点だけに付ける（開いた端は四角の輪）。</summary>
    static void DrawCutPoint(DrawingContext dc, Point c, bool square, bool hover, bool selected)
    {
        double r = hover ? CutEndRadius + HoverBonus : CutEndRadius;
        double q = r + RingGap + 1;
        if (square)
        {
            if (selected) dc.DrawRectangle(null, CutRingPen, new Rect(c.X - q, c.Y - q, 2 * q, 2 * q));
            var rect = new Rect(c.X - r, c.Y - r, 2 * r, 2 * r);
            dc.DrawRectangle(null, HaloPen, rect);
            dc.DrawRectangle(CutBrush, WhitePen, rect);
        }
        else
        {
            if (selected) dc.DrawEllipse(null, CutRingPen, c, q, q);
            dc.DrawEllipse(null, HaloPen, c, r, r);
            dc.DrawEllipse(CutBrush, WhitePen, c, r, r);
        }
    }

    // ───────────── 当たり判定 ─────────────

    Hit HitTest(Point d, View v)
    {
        var eff = host.KaiEffect;
        if (eff == null) return default;
        var best = new Hit(HitKind.None, null, default);
        double bestD2 = PointHitRadius * PointHitRadius;

        void Try(HitKind kind, object model, double x, double y)
        {
            var p = v.ToDisplay(x, y);
            double d2 = (p - d).LengthSquared;
            if (d2 <= bestD2) { bestD2 = d2; best = new Hit(kind, model, new Point(x, y)); }
        }

        // 下に描くものから順に調べ、同じ距離なら上に描いたものを選ぶ（重なりの領域は一番下）
        foreach (var g in eff.Regions)
            foreach (var p in g.Points) Try(HitKind.RegionPoint, p, p.X, p.Y);
        if (host.Tab == KaiTab.Bone)
        {
            foreach (var p in eff.Pins) Try(HitKind.Pin, p, p.RestX, p.RestY);
            foreach (var b in eff.Bones) Try(HitKind.Bone, b, b.JointX, b.JointY);
        }
        else
        {
            foreach (var p in eff.Pins) Try(HitKind.Pin, p, p.RestX, p.RestY);
        }
        foreach (var c in eff.Cuts)
            foreach (var p in c.Points) Try(HitKind.CutPoint, p, p.X, p.Y);
        if (best.Kind != HitKind.None) return best;

        // 切れ込みの線（線から 6px 以内）。両方のタブで、ボーン間の線より優先する
        double bestC2 = LineHitRadius * LineHitRadius;
        foreach (var c in eff.Cuts)
        {
            var pts = c.Points;
            for (int i = 0; i + 1 < pts.Count; i++)
            {
                var a = v.ToDisplay(pts[i].X, pts[i].Y);
                var b = v.ToDisplay(pts[i + 1].X, pts[i + 1].Y);
                var ab = b - a;
                double len2 = ab.LengthSquared;
                if (len2 < 1e-9) continue;
                double t = Math.Clamp(Vector.Multiply(d - a, ab) / len2, 0, 1);
                var q = a + ab * t;
                double d2 = (q - d).LengthSquared;
                if (d2 <= bestC2) { bestC2 = d2; best = new Hit(HitKind.CutLine, c, v.ToLocal(q), i); }
            }
        }
        // 重なりの領域の線（最後の点から最初の点へ戻る線も含む）。切れ込みの線と同じ扱いで、近いほう
        foreach (var g in eff.Regions)
        {
            var pts = g.Points;
            if (pts.Count < 2) continue;
            for (int i = 0; i < pts.Count; i++)
            {
                var a = v.ToDisplay(pts[i].X, pts[i].Y);
                var b = v.ToDisplay(pts[(i + 1) % pts.Count].X, pts[(i + 1) % pts.Count].Y);
                var ab = b - a;
                double len2 = ab.LengthSquared;
                if (len2 < 1e-9) continue;
                double t = Math.Clamp(Vector.Multiply(d - a, ab) / len2, 0, 1);
                var q = a + ab * t;
                double d2 = (q - d).LengthSquared;
                if (d2 < bestC2 || (d2 <= bestC2 && best.Kind != HitKind.CutLine)) { bestC2 = d2; best = new Hit(HitKind.RegionLine, g, v.ToLocal(q), i); }
            }
        }
        if (best.Kind != HitKind.None || host.Tab != KaiTab.Bone) return best;

        // ボーン間の線（線から 6px 以内、両端 5% を除く）
        var map = new Dictionary<Guid, KaiBone>();
        foreach (var b in eff.Bones) map.TryAdd(b.Id, b);
        double bestL2 = LineHitRadius * LineHitRadius;
        foreach (var b in eff.Bones)
        {
            if (b.ParentId == Guid.Empty || b.ParentId == b.Id || !map.TryGetValue(b.ParentId, out var parent)) continue;
            var a = v.ToDisplay(parent.JointX, parent.JointY);
            var c = v.ToDisplay(b.JointX, b.JointY);
            var ab = c - a;
            double len2 = ab.LengthSquared;
            if (len2 < 1e-9) continue;
            double t = Vector.Multiply(d - a, ab) / len2;
            if (t < LineEndSkip || t > 1 - LineEndSkip) continue;
            var q = a + ab * t;
            double d2 = (q - d).LengthSquared;
            if (d2 <= bestL2) { bestL2 = d2; best = new Hit(HitKind.BoneLine, b, v.ToLocal(q)); }
        }
        return best;
    }

    // ───────────── キー ─────────────

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        // キャンバスにフォーカスがあるときだけ受ける。Esc で描いている途中の領域をやめる
        if (e.Key == Key.Escape && host.Drawer != null)
        {
            e.Handled = true;
            host.CancelDrawing();
        }
    }

    // ───────────── マウス ─────────────

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = true;
        if (panning || dragModel != null) return;
        Focus();
        if (GetView() is not View v || host.KaiEffect == null) return;
        var pos = e.GetPosition(this);
        if (host.Drawer != null)
        {
            // 領域を描いている途中：クリックで点を置く、ダブルクリック（2回目のクリック）で閉じる
            if (e.ClickCount >= 2) host.DrawDoubleClick();
            else host.DrawClick(v.ToLocal(pos), PointHitRadius / v.Scale);
            return;
        }
        var hit = HitTest(pos, v);
        object? drag = null;
        switch (hit.Kind)
        {
            case HitKind.Pin:
                if (host.Tab == KaiTab.Pin) { host.SelectFromCanvas(hit.Model); drag = hit.Model; }
                else if (host.Selection is KaiBone) host.TogglePinBinding((KaiPin)hit.Model!);
                break;
            case HitKind.Bone:
                host.SelectFromCanvas(hit.Model);
                drag = hit.Model;
                break;
            case HitKind.CutPoint:
                host.SelectFromCanvas(hit.Model);
                drag = hit.Model;
                break;
            case HitKind.CutLine:
                drag = host.InsertCutPoint((KaiCut)hit.Model!, hit.Index, hit.Local);
                break;
            case HitKind.RegionPoint:
                host.SelectFromCanvas(hit.Model);
                drag = hit.Model;
                break;
            case HitKind.RegionLine:
                drag = host.InsertRegionPoint((KaiRegion)hit.Model!, hit.Index, hit.Local);
                break;
            case HitKind.BoneLine:
                drag = host.InsertBoneOnLine((KaiBone)hit.Model!, hit.Local);
                break;
            default:
                var local = v.ToLocal(pos);
                drag = host.Tab == KaiTab.Pin ? host.AddPinAt(local) : host.AddBoneAt(local);
                break;
        }
        ClearHover();
        if (drag == null) return;
        dragModel = drag;
        dragStart = pos;
        dragMoved = false;
        var cur = ModelPoint(drag);
        dragGrab = cur - v.ToLocal(pos);
        CaptureMouse();
    }

    static Point ModelPoint(object model) => model switch
    {
        KaiPin p => new Point(p.RestX, p.RestY),
        KaiBone b => new Point(b.JointX, b.JointY),
        KaiCutPoint c => new Point(c.X, c.Y),
        KaiRegionPoint r => new Point(r.X, r.Y),
        _ => default,
    };

    static void SetModelPoint(object model, Point p)
    {
        double x = Math.Round(p.X, 1), y = Math.Round(p.Y, 1);
        switch (model)
        {
            case KaiPin pin: pin.RestX = x; pin.RestY = y; break;
            case KaiBone b: b.JointX = x; b.JointY = y; break;
            case KaiCutPoint c: c.X = x; c.Y = y; break;
            case KaiRegionPoint r: r.X = x; r.Y = y; break;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);
        if (panning)
        {
            var d = pos - panLast;
            if (!panMoved && Math.Abs(pos.X - panLast.X) < PanThreshold && Math.Abs(pos.Y - panLast.Y) < PanThreshold) return;
            panMoved = true;
            offsetX -= d.X;
            offsetY -= d.Y;
            panLast = pos;
            InvalidateVisual();
            ViewChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (GetView() is not View v) return;
        if (dragModel != null)
        {
            if (!dragMoved)
            {
                if ((pos - dragStart).Length < DragThreshold) return;
                dragMoved = true;
                frozenContent = v.RawContent; // ドラッグ中は表示の範囲を変えない（点がマウスから離れないように）
                host.RaiseBeginEdit();
            }
            try { SetModelPoint(dragModel, v.ToLocal(pos) + dragGrab); }
            catch (Exception ex) { KaiLog.Error("点の移動に失敗しました", ex); }
            return;
        }
        if (host.Drawer != null)
        {
            drawCursor = v.ToLocal(pos);
            InvalidateVisual();
            return;
        }
        UpdateHover(pos, v);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (dragModel != null)
        {
            e.Handled = true;
            ReleaseMouseCapture(); // OnLostMouseCapture で終える
            EndDrag();
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndDrag();
        if (panning) { panning = false; panMoved = false; }
    }

    void EndDrag()
    {
        if (dragModel == null) return;
        bool moved = dragMoved;
        dragModel = null;
        dragMoved = false;
        frozenContent = null;
        if (moved) host.RaiseEndEdit();
        Refresh();
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        e.Handled = true;
        if (dragModel != null || panning) return;
        if (host.Drawer != null) { host.CancelDrawing(); return; }
        if (GetView() is not View v) return;
        var hit = HitTest(e.GetPosition(this), v);
        // 領域の点の右クリックはその点を消す（点が 3 つの領域では何もしない）
        if (hit.Kind == HitKind.RegionPoint) { ClearHover(); host.RemoveRegionPoint((KaiRegionPoint)hit.Model!); return; }
        // 中間点の右クリックはその点を消す（両方のタブ。始点・終点は何もしない）
        if (hit.Kind == HitKind.CutPoint) { ClearHover(); host.RemoveCutPoint((KaiCutPoint)hit.Model!); return; }
        if (host.Tab == KaiTab.Bone && hit.Kind == HitKind.None) host.SelectFromCanvas(null);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton != MouseButton.Middle || dragModel != null) return;
        panning = true;
        panMoved = false;
        panLast = e.GetPosition(this);
        Focus();
        CaptureMouse();
        ClearHover();
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton != MouseButton.Middle || !panning) return;
        panning = false;
        panMoved = false;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || e.Delta == 0) return; // Ctrl なしはプロパティ欄のスクロールに回す
        e.Handled = true;
        if (GetView() is not View v) return;
        var pos = e.GetPosition(this);
        var local = v.ToLocal(pos);
        double z = Math.Clamp(zoom * (e.Delta > 0 ? ZoomStep : 1 / ZoomStep), MinZoom, MaxZoom);
        if (z == zoom) return;
        zoom = z;
        if (GetView() is View v2)
        {
            var p = v2.ToDisplay(local);
            offsetX += p.X - pos.X;
            offsetY += p.Y - pos.Y;
        }
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (dragModel == null) ClearHover();
        if (host.Drawer != null && drawCursor != null) { drawCursor = null; InvalidateVisual(); }
    }

    void UpdateHover(Point pos, View v)
    {
        var hit = HitTest(pos, v);
        object? model = null;
        Point? ghost = null, cutGhost = null, regionGhost = null;
        KaiBone? line = null;
        switch (hit.Kind)
        {
            case HitKind.Pin:
                if (host.Tab == KaiTab.Pin || host.Selection is KaiBone) model = hit.Model;
                break;
            case HitKind.Bone:
            case HitKind.CutPoint:
            case HitKind.RegionPoint:
                model = hit.Model;
                break;
            case HitKind.RegionLine:
                if (((KaiRegion)hit.Model!).Points.Count < KaiRegion.MaxPoints) regionGhost = v.ToDisplay(hit.Local);
                break;
            case HitKind.CutLine:
                if (((KaiCut)hit.Model!).Points.Count < KaiCut.MaxPoints) cutGhost = v.ToDisplay(hit.Local);
                break;
            case HitKind.BoneLine:
                line = (KaiBone)hit.Model!;
                ghost = v.ToDisplay(hit.Local);
                break;
        }
        if (ReferenceEquals(model, hoverModel) && ReferenceEquals(line, hoverLine) && Nullable.Equals(ghost, hoverGhost) && Nullable.Equals(cutGhost, hoverCutGhost) && Nullable.Equals(regionGhost, hoverRegionGhost)) return;
        hoverModel = model;
        hoverLine = line;
        hoverGhost = ghost;
        hoverCutGhost = cutGhost;
        hoverRegionGhost = regionGhost;
        InvalidateVisual();
    }

    void ClearHover()
    {
        if (hoverModel == null && hoverLine == null && hoverGhost == null && hoverCutGhost == null && hoverRegionGhost == null) return;
        hoverModel = null;
        hoverLine = null;
        hoverGhost = null;
        hoverCutGhost = null;
        hoverRegionGhost = null;
        InvalidateVisual();
    }
}
