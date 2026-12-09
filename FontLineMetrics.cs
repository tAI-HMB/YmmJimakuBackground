using Vortice.DirectWrite;
using YukkuriMovieMaker.Plugin;
using YukkuriMovieMaker.Settings;
using FontWeight = Vortice.DirectWrite.FontWeight;
using FontStyle = Vortice.DirectWrite.FontStyle;
using FontStretch = Vortice.DirectWrite.FontStretch;

namespace YmmJimakuBackground;

/// <summary>
/// YMM4のテキストと同じ条件で、1行ぶんの行の高さ・ベースラインと、文字の上端・下端（ベースラインからの距離）を求める。
/// </summary>
internal readonly record struct FontLineMetrics(float LineHeight, float Baseline, float Above, float Below)
{
    static readonly IDWriteFactory factory = DWrite.DWriteCreateFactory<IDWriteFactory>();

    public static FontLineMetrics Measure(string fontName, float fontSize, bool isBold, bool isItalic, HeightBasis basis)
    {
        // YMM4本体（TextFormatDescription）と同じ方法でフォントを解決する
        var font = SettingsBase<FontSettings>.Default.SystemFonts
            .Concat(SettingsBase<FontSettings>.Default.CustomFonts)
            .FirstOrDefault(f => f.FontName == fontName) ?? new Font();
        var familyName = font.CanonicalFontName ?? string.Empty;
        var weight = (FontWeight)(isBold && font.CanonicalFontWeight < YukkuriMovieMaker.Settings.FontWeight.Bold
            ? YukkuriMovieMaker.Settings.FontWeight.Bold
            : font.CanonicalFontWeight);
        var style = (FontStyle)(isItalic ? YukkuriMovieMaker.Settings.FontStyle.Italic : font.CanonicalFontStyle);
        var stretch = (FontStretch)font.CanonicalFontStretch;

        var faceMetrics = TryGetFontMetrics(familyName, weight, style, stretch, out var hasKana);

        // 既定の行間での1行の高さとベースライン（YMM4と同じくDirectWriteに計算させる）
        using var format = factory.CreateTextFormat(familyName, weight, style, stretch, fontSize);
        format.WordWrapping = WordWrapping.NoWrap;
        using var layout = factory.CreateTextLayout(hasKana ? "あ" : "A", format, 0, 0);
        var line = layout.LineMetrics[0];

        float above, below;
        if (faceMetrics is { } m && m.DesignUnitsPerEm > 0)
        {
            var scale = fontSize / m.DesignUnitsPerEm;
            if (basis == HeightBasis.GlyphBox)
            {
                above = m.GlyphBoxTop * scale;
                below = -m.GlyphBoxBottom * scale;
            }
            else
            {
                above = m.Ascent * scale;
                below = m.Descent * scale;
            }
        }
        else
        {
            // フォントの情報が取れないとき（追加フォントなど）は行の情報から求める
            above = line.Baseline;
            below = line.Height - line.Baseline;
        }
        return new FontLineMetrics(line.Height, line.Baseline, above, below);
    }

    static FontMetrics1? TryGetFontMetrics(string familyName, FontWeight weight, FontStyle style, FontStretch stretch, out bool hasKana)
    {
        hasKana = true;
        try
        {
            using var collection = factory.GetSystemFontCollection(false);
            if (!collection.FindFamilyName(familyName, out var index))
                return null;
            using var family = collection.GetFontFamily(index);
            using var dwFont = family.GetFirstMatchingFont(weight, stretch, style);
            hasKana = dwFont.HasCharacter('あ');
            using var font1 = dwFont.QueryInterface<IDWriteFont1>();
            return font1.Metrics;
        }
        catch
        {
            return null;
        }
    }
}
