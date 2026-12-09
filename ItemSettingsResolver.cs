using System.Collections;
using System.Reflection;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Player.Video;

namespace YmmJimakuBackground;

/// <summary>字幕の描画に使われている設定。</summary>
internal readonly record struct JimakuSettings(
    string Font, float FontSize, bool IsBold, bool IsItalic, float LineHeight, VerticalBase VerticalBase, bool IsVertical);

/// <summary>
/// エフェクトが付いているテキスト／ボイスアイテムをタイムラインから探し、字幕の設定を読み取る。
/// プラグインAPIにはアイテムを取る手段がないため、YMM4本体の型をリフレクションでたどる。
/// </summary>
internal static class ItemSettingsResolver
{
    const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance;

    public static bool TryResolve(EffectDescription desc, object effect, ref object? cachedItem, out JimakuSettings settings)
    {
        settings = default;
        try
        {
            if (cachedItem is null || !ContainsEffect(cachedItem, effect))
                cachedItem = FindItem(desc, effect);
            return cachedItem is not null && TryRead(cachedItem, desc, out settings);
        }
        catch
        {
            cachedItem = null;
            return false;
        }
    }

    static object? FindItem(EffectDescription desc, object effect)
    {
        var scenes = desc.Scenes?.ToList() ?? [];
        // 描画中のシーンから先に探す
        foreach (var scene in scenes.OrderBy(s => s.ID == desc.SceneId ? 0 : 1))
        {
            var timeline = GetProperty(scene, "Timeline");
            if (timeline is null || GetProperty(timeline, "Items") is not IEnumerable items)
                continue;
            object? fallback = null;
            foreach (var item in items)
            {
                if (item is null || !ContainsEffect(item, effect))
                    continue;
                // キャラクターの字幕エフェクトは複数のボイスで共有されるので、同じレイヤーのものを優先
                if (GetProperty(item, "Layer") is int layer && layer == desc.Layer)
                    return item;
                fallback ??= item;
            }
            if (fallback is not null)
                return fallback;
        }
        return null;
    }

    static bool ContainsEffect(object item, object effect)
    {
        var iface = item.GetType().GetInterfaces().FirstOrDefault(i => i.Name == "IVideoItem");
        var prop = iface?.GetProperty("VideoEffects");
        if (prop?.GetValue(item) is not IEnumerable effects)
            return false;
        foreach (var e in effects)
        {
            if (ReferenceEquals(e, effect))
                return true;
        }
        return false;
    }

    static bool TryRead(object item, EffectDescription desc, out JimakuSettings settings)
    {
        settings = default;
        var source = item;
        var typeName = item.GetType().Name;
        if (typeName == "VoiceItem")
        {
            // 字幕の表示が「個別設定」ならアイテムの値、それ以外はキャラクターの値（YMM4本体と同じ）
            var visibility = GetProperty(item, "JimakuVisibility")?.ToString();
            if (visibility != "Custom")
                source = GetProperty(item, "Character") ?? item;
        }
        else if (typeName != "TextItem")
        {
            return false;
        }

        if (GetProperty(source, "Font") is not string font
            || GetProperty(source, "FontSize") is not Animation fontSize
            || GetProperty(source, "LineHeight2") is not Animation lineHeight)
            return false;
        var isBold = GetProperty(source, "Bold") is true;
        var isItalic = GetProperty(source, "Italic") is true;
        var basePoint = GetProperty(source, "BasePoint")?.ToString() ?? "";

        var frame = desc.ItemPosition.Frame;
        var length = desc.ItemDuration.Frame;
        var fps = desc.FPS;

        var isVertical = basePoint.StartsWith('V');
        var verticalBase = basePoint.EndsWith("Top") ? VerticalBase.Top
            : basePoint.EndsWith("Bottom") ? VerticalBase.Bottom
            : VerticalBase.Center;

        settings = new JimakuSettings(
            font,
            (float)Math.Max(1.0, fontSize.GetValue(frame, length, fps)),
            isBold,
            isItalic,
            (float)lineHeight.GetValue(frame, length, fps),
            verticalBase,
            isVertical);
        return true;
    }

    static object? GetProperty(object target, string name)
    {
        // 同名プロパティが複数ある（new で隠している）場合に備えて、いちばん派生した型のものを使う
        var type = target.GetType();
        while (type is not null)
        {
            var prop = type.GetProperty(name, Public | BindingFlags.DeclaredOnly);
            if (prop is not null && prop.GetIndexParameters().Length == 0)
                return prop.GetValue(target);
            type = type.BaseType;
        }
        return null;
    }
}
