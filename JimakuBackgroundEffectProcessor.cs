using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.Direct2D1.Effects;
using Vortice.DXGI;
using Vortice.Mathematics;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Player.Video;
using MediaColor = System.Windows.Media.Color;

namespace YmmJimakuBackground;

internal sealed class JimakuBackgroundEffectProcessor : IVideoEffectProcessor
{
    readonly record struct MetricsKey(string Font, float FontSize, bool IsBold, bool IsItalic, HeightBasis Basis);

    readonly record struct BackgroundKey(string Rects, MediaColor Color, float Radius);

    const int MaxScanSize = 8192;

    readonly IGraphicsDevicesAndContext devices;
    readonly JimakuBackgroundEffect item;

    // 背景（下）＋ 入力（上）を重ねる
    readonly Composite composite;
    readonly ID2D1Image output;

    ID2D1Image? input;
    ID2D1CommandList? background;
    BackgroundKey? lastBackgroundKey;
    bool hasBackground;

    object? sourceItem;
    VerticalBase verticalBase;
    MetricsKey? lastKey;
    FontLineMetrics metrics;

    // 行ごとの文字の幅を調べるための作業用ビットマップ
    ID2D1Bitmap1? scanTarget;
    ID2D1Bitmap1? scanReadback;
    int scanWidth, scanHeight;

    public JimakuBackgroundEffectProcessor(IGraphicsDevicesAndContext devices, JimakuBackgroundEffect item)
    {
        this.devices = devices;
        this.item = item;
        composite = new Composite(devices.DeviceContext) { Mode = CompositeMode.SourceOver };
        output = composite.Output;
    }

    public ID2D1Image Output => hasBackground
        ? output
        : input ?? throw new InvalidOperationException("Input is not set.");

    public void SetInput(ID2D1Image? input)
    {
        this.input = input;
        composite.SetInput(1, input, true);
    }

    public void ClearInput()
    {
        input = null;
        composite.SetInput(1, null, true);
    }

    public DrawDescription Update(EffectDescription desc)
    {
        var draw = desc.DrawDescription;
        hasBackground = false;
        if (input is null)
            return draw;

        var dc = devices.DeviceContext;
        var ink = dc.GetImageLocalBounds(input);
        if (!(ink.Right > ink.Left) || !(ink.Bottom > ink.Top) || !float.IsFinite(ink.Left) || !float.IsFinite(ink.Top)
            || !float.IsFinite(ink.Right) || !float.IsFinite(ink.Bottom))
            return draw; // 文字が無い（空白だけ・まだ表示前など）ときは塗らない

        var frame = desc.ItemPosition.Frame;
        var length = desc.ItemDuration.Frame;
        var fps = desc.FPS;

        JimakuSettings settings;
        if (!item.IsAuto || !ItemSettingsResolver.TryResolve(desc, item, ref sourceItem, out settings))
        {
            settings = new JimakuSettings(
                item.Font ?? string.Empty,
                (float)Math.Max(1.0, item.FontSize.GetValue(frame, length, fps)),
                item.IsBold,
                item.IsItalic,
                (float)item.LineHeight.GetValue(frame, length, fps),
                item.VerticalBase,
                false);
        }
        if (settings.IsVertical)
            return draw; // 縦書きは未対応
        verticalBase = settings.VerticalBase;

        var key = new MetricsKey(settings.Font, settings.FontSize, settings.IsBold, settings.IsItalic, item.HeightBasis);
        if (lastKey != key)
        {
            try
            {
                metrics = FontLineMetrics.Measure(key.Font, key.FontSize, key.IsBold, key.IsItalic, key.Basis);
                lastKey = key;
            }
            catch
            {
                return draw;
            }
        }

        var rate = Math.Max(0f, settings.LineHeight / 100f);
        var padX = (float)item.PaddingX.GetValue(frame, length, fps);
        var padY = (float)item.PaddingY.GetValue(frame, length, fps);
        var radius = (float)Math.Max(0, item.CornerRadius.GetValue(frame, length, fps));

        var lineCount = EstimateLineCount(ink.Top, ink.Bottom, rate);
        var lines = Enumerable.Range(0, lineCount).Select(i => GetLineRange(i, lineCount, rate)).ToArray();

        // 行ごとの文字の左右端。1行だけなら画像の範囲がそのまま使える
        (float Left, float Right)?[] extents;
        if (lineCount == 1)
            extents = [(ink.Left, ink.Right)];
        else
            extents = ScanLineExtents(ink, lines, settings.FontSize) ?? lines.Select(_ => ((float, float)?)(ink.Left, ink.Right)).ToArray();

        var rects = new List<Vector4>();
        if (item.IsPerLine)
        {
            // 行の高さに関係なく、各行の背景はフォントの高さで塗る（重なった部分は1つの形にまとめる）
            for (var i = 0; i < lineCount; i++)
            {
                if (extents[i] is { } x)
                    rects.Add(new Vector4(x.Left - padX, lines[i].Top - padY, x.Right + padX, lines[i].Bottom + padY));
            }
        }
        else
        {
            var used = Enumerable.Range(0, lineCount).Where(i => extents[i] is not null).ToArray();
            if (used.Length > 0)
            {
                rects.Add(new Vector4(
                    used.Min(i => extents[i]!.Value.Left) - padX,
                    lines[used.First()].Top - padY,
                    used.Max(i => extents[i]!.Value.Right) + padX,
                    lines[used.Last()].Bottom + padY));
            }
        }
        rects.RemoveAll(r => !(r.Z > r.X) || !(r.W > r.Y));

        if (rects.Count == 0)
            return draw;

        UpdateBackground(rects, item.Color, radius);
        hasBackground = true;
        return draw;
    }

    void UpdateBackground(List<Vector4> rects, MediaColor color, float radius)
    {
        var key = new BackgroundKey(string.Join(";", rects.Select(r => $"{r.X:F2},{r.Y:F2},{r.Z:F2},{r.W:F2}")), color, radius);
        if (background is not null && lastBackgroundKey == key)
            return;

        var dc = devices.DeviceContext;
        var factory = dc.Factory;
        var list = dc.CreateCommandList();
        var oldTarget = dc.Target;
        var oldTransform = dc.Transform;
        try
        {
            dc.Target = list;
            dc.BeginDraw();
            dc.Clear(null);
            dc.Transform = Matrix3x2.Identity;
            using var brush = dc.CreateSolidColorBrush(new Color4(color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f));

            // 行どうしが重なっても重なった部分が濃くならないよう、1つの図形にまとめて塗る
            var geometries = rects.Select(r => (ID2D1Geometry)factory.CreateRoundedRectangleGeometry(
                new RoundedRectangle(new Rect(r.X, r.Y, r.Z - r.X, r.W - r.Y), radius, radius))).ToArray();
            try
            {
                using var group = factory.CreateGeometryGroup(FillMode.Winding, geometries);
                dc.FillGeometry(group, brush);
            }
            finally
            {
                foreach (var g in geometries)
                    g.Dispose();
            }
            dc.EndDraw();
        }
        finally
        {
            dc.Target = oldTarget;
            dc.Transform = oldTransform;
            oldTarget?.Dispose();
        }
        list.Close();

        composite.SetInput(0, list, true);
        background?.Dispose();
        background = list;
        lastBackgroundKey = key;
    }

    /// <summary>
    /// 入力をビットマップに描いて、各行の帯の中で文字（不透明な画素）がある左端と右端を調べる。
    /// 文字装飾やタイプライター表示にもそのまま追従できる。
    /// </summary>
    (float Left, float Right)?[]? ScanLineExtents(Vortice.RawRectF ink, (float Top, float Bottom)[] lines, float fontSize)
    {
        var left = (int)Math.Floor(ink.Left);
        var top = (int)Math.Floor(ink.Top);
        var width = (int)Math.Ceiling(ink.Right) - left;
        var height = (int)Math.Ceiling(ink.Bottom) - top;
        if (width <= 0 || height <= 0 || width > MaxScanSize || height > MaxScanSize)
            return null;

        var dc = devices.DeviceContext;
        EnsureScanBitmaps(width, height);

        var oldTarget = dc.Target;
        var oldTransform = dc.Transform;
        try
        {
            dc.Target = scanTarget;
            dc.BeginDraw();
            dc.Clear(null);
            dc.Transform = Matrix3x2.CreateTranslation(-left, -top);
            dc.DrawImage(input!);
            dc.EndDraw();
        }
        finally
        {
            dc.Target = oldTarget;
            dc.Transform = oldTransform;
            oldTarget?.Dispose();
        }

        var readback = scanReadback!;
        readback.CopyFromBitmap(new Int2(0, 0), scanTarget!, new RectI(0, 0, width, height));
        var map = readback.Map(MapOptions.Read);
        try
        {
            // 横1列ごとに、文字のある画素の数と左端・右端を調べる
            var counts = new int[height];
            var rowMin = new int[height];
            var rowMax = new int[height];
            var buffer = new byte[width * 4];
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(map.Bits + y * (int)map.Pitch, buffer, 0, buffer.Length);
                int count = 0, minX = -1, maxX = -1;
                for (var x = 0; x < width; x++)
                {
                    if (buffer[x * 4 + 3] == 0)
                        continue;
                    count++;
                    if (minX < 0)
                        minX = x;
                    maxX = x;
                }
                counts[y] = count;
                rowMin[y] = minX;
                rowMax[y] = maxX;
            }

            // 行の境目は、隣り合う行の文字の中心どうしの間で「文字がいちばん少ない列」（行間のすき間）にする。
            // フォントの高さで機械的に区切ると、行間を詰めたときに上の行の文字が下の行に数えられてしまうため
            var splits = new int[lines.Length + 1];
            splits[0] = 0;
            splits[lines.Length] = height;
            for (var i = 0; i < lines.Length - 1; i++)
            {
                var c0 = GlyphCenter(lines[i], fontSize) - top;
                var c1 = GlyphCenter(lines[i + 1], fontSize) - top;
                var from = Math.Clamp((int)Math.Ceiling(c0), splits[i], height);
                var to = Math.Clamp((int)Math.Floor(c1), from, height);
                var mid = (c0 + c1) / 2;
                var best = Math.Clamp((int)Math.Round(mid), from, to);
                for (var y = from; y <= to && y < height; y++)
                {
                    if (counts[y] < counts[best] || (counts[y] == counts[best] && Math.Abs(y - mid) < Math.Abs(best - mid)))
                        best = y;
                }
                splits[i + 1] = best;
            }

            (float, float)? Extent(int y0, int y1)
            {
                y0 = Math.Clamp(y0, 0, height);
                y1 = Math.Clamp(y1, 0, height);
                int minX = int.MaxValue, maxX = -1;
                for (var y = y0; y < y1; y++)
                {
                    if (rowMax[y] < 0)
                        continue;
                    minX = Math.Min(minX, rowMin[y]);
                    maxX = Math.Max(maxX, rowMax[y]);
                }
                return maxX >= 0 ? (left + minX, left + maxX + 1) : null;
            }

            // 1行の文字（縁取り込み）がベースラインから上下にどこまで広がるかを、字幕全体の上端・下端から求める
            // （1行目の上端と最終行の下端は、隣の行の影響を受けないため）
            var baselines = lines.Select(l => l.Top + metrics.Above - top).ToArray();
            var glyphAbove = Math.Max(baselines[0] - 0f, fontSize * 0.88f);
            var glyphBelow = Math.Max(height - baselines[^1], fontSize * 0.12f);

            var result = new (float, float)?[lines.Length];
            for (var i = 0; i < lines.Length; i++)
            {
                // 幅は、その行の文字だけがある高さ（隣の行の文字が届かない範囲）で測る。
                // 行間を詰めて上下の文字が縦に重なっても、隣の行の幅に引っぱられない
                var y0 = baselines[i] - glyphAbove;
                var y1 = baselines[i] + glyphBelow;
                if (i > 0)
                    y0 = Math.Max(y0, baselines[i - 1] + glyphBelow);
                if (i < lines.Length - 1)
                    y1 = Math.Min(y1, baselines[i + 1] - glyphAbove);
                var own = y1 > y0 ? Extent((int)Math.Ceiling(y0), (int)Math.Floor(y1)) : null;
                // 重なりが大きすぎてその行だけの高さが無いときは、行の境目で区切った帯で測る
                result[i] = own ?? Extent(splits[i], splits[i + 1]);
            }
            return result;
        }
        finally
        {
            readback.Unmap();
        }
    }

    /// <summary>行の文字（全角の字面）の縦の中心。ベースラインから約0.38em上。</summary>
    float GlyphCenter((float Top, float Bottom) line, float fontSize) => line.Top + metrics.Above - fontSize * 0.38f;

    void EnsureScanBitmaps(int width, int height)
    {
        if (scanTarget is not null && scanWidth >= width && scanHeight >= height && scanWidth == width && scanHeight == height)
            return;
        scanTarget?.Dispose();
        scanReadback?.Dispose();
        var dc = devices.DeviceContext;
        var format = new PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied);
        scanTarget = dc.CreateBitmap(new SizeI(width, height), IntPtr.Zero, 0,
            new BitmapProperties1(format, 96, 96, BitmapOptions.Target));
        scanReadback = dc.CreateBitmap(new SizeI(width, height), IntPtr.Zero, 0,
            new BitmapProperties1(format, 96, 96, BitmapOptions.CpuRead | BitmapOptions.CannotDraw));
        scanWidth = width;
        scanHeight = height;
    }

    /// <summary>
    /// i行目（0始まり）の文字の上端〜下端を求める。
    /// YMM4本体（TextLayoutDescription.CalculateDrawingPosition）の配置計算を再現している。
    /// </summary>
    (float Top, float Bottom) GetLineRange(int index, int lines, float rate)
    {
        var hd = metrics.LineHeight;
        var bd = metrics.Baseline;
        var hc = hd * rate; // 行の高さ（%）は DirectWrite の比例行間として効く
        var bc = bd * rate;

        var num = bc - bd;
        var num2 = (hc - bc) - (hd - bd);
        var total = hc * lines;
        float layoutTop, shift;
        switch (verticalBase)
        {
            case VerticalBase.Center:
                layoutTop = -total / 2;
                shift = (num2 - num) / 2;
                break;
            case VerticalBase.Bottom:
                layoutTop = -total;
                shift = num2;
                break;
            default:
                layoutTop = 0;
                shift = -num;
                break;
        }
        var baseline = layoutTop + shift + bc + hc * index;
        return (baseline - metrics.Above, baseline + metrics.Below);
    }

    int EstimateLineCount(float inkTop, float inkBottom, float rate)
    {
        float Score(int n) => Math.Abs(GetLineRange(0, n, rate).Top - inkTop) + Math.Abs(GetLineRange(n - 1, n, rate).Bottom - inkBottom);
        var best = 1;
        var bestScore = Score(1);
        for (var n = 2; n <= 100; n++)
        {
            var score = Score(n);
            if (score >= bestScore)
                break;
            best = n;
            bestScore = score;
        }
        return best;
    }

    public void Dispose()
    {
        composite.SetInput(0, null, true);
        composite.SetInput(1, null, true);
        output.Dispose();
        composite.Dispose();
        background?.Dispose();
        scanTarget?.Dispose();
        scanReadback?.Dispose();
    }
}
