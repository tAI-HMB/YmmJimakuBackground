using System.ComponentModel.DataAnnotations;
using System.Windows.Media;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Controls;
using YukkuriMovieMaker.Exo;
using YukkuriMovieMaker.ItemEditor.CustomVisibilityAttributes;
using YukkuriMovieMaker.Player.Video;
using YukkuriMovieMaker.Plugin.Effects;

namespace YmmJimakuBackground;

public enum VerticalBase
{
    [Display(Name = "上", Description = "基準位置が「左上・中央上・右上」のとき")] Top,
    [Display(Name = "中央", Description = "基準位置が「左中央・中央・右中央」のとき")] Center,
    [Display(Name = "下", Description = "基準位置が「左下・中央下・右下」のとき")] Bottom,
}

public enum HeightBasis
{
    [Display(Name = "フォントの高さ", Description = "フォントのアセント＋ディセント（多くのフォントでいちばん背の高い文字が収まる高さ）")] AscentDescent,
    [Display(Name = "全文字の最大範囲", Description = "フォントに入っている全文字の字形を重ねた範囲（ascent+descentより広いことがある）")] GlyphBox,
}

/// <summary>
/// 字幕（テキスト）の後ろに背景を塗る。
/// 横幅は各行の実際の文字の幅、縦幅はフォントでいちばん背の高い文字に合わせる。
/// </summary>
[VideoEffect("字幕の背景", ["テキスト"], ["字幕", "背景", "座布団", "帯", "行", "background"], IsAviUtlSupported = false)]
public class JimakuBackgroundEffect : VideoEffectBase
{
    bool isAuto = true;
    string font = "メイリオ";
    bool isBold;
    bool isItalic;
    VerticalBase verticalBase = VerticalBase.Top;
    Color color = Color.FromArgb(160, 0, 0, 0);
    bool isPerLine = true;
    HeightBasis heightBasis = HeightBasis.AscentDescent;

    public override string Label => "字幕の背景";

    [Display(GroupName = "背景", Name = "色", Description = "背景の色（透明度も指定できる）", Order = 10)]
    [ColorPicker]
    public Color Color { get => color; set => Set(ref color, value); }

    [Display(GroupName = "背景", Name = "行ごとに塗る", Description = "ONで行ごとにその行の文字の幅で塗る。OFFでいちばん長い行の幅でまとめて塗る", Order = 20)]
    [ToggleSlider]
    public bool IsPerLine { get => isPerLine; set => Set(ref isPerLine, value); }

    [Display(GroupName = "背景", Name = "左右の余白", Description = "文字の左右にはみ出させる幅（マイナスで狭める）", Order = 30)]
    [AnimationSlider("F1", "px", -20, 50)]
    public Animation PaddingX { get; } = new Animation(10, -10000, 10000);

    [Display(GroupName = "背景", Name = "上下の余白", Description = "フォントの高さの上下にはみ出させる幅（マイナスで狭める）", Order = 40)]
    [AnimationSlider("F1", "px", -20, 50)]
    public Animation PaddingY { get; } = new Animation(0, -10000, 10000);

    [Display(GroupName = "背景", Name = "角の丸み", Order = 50)]
    [AnimationSlider("F1", "px", 0, 50)]
    public Animation CornerRadius { get; } = new Animation(0, 0, 10000);

    [Display(GroupName = "背景", Name = "高さの基準", Description = "縦幅をどの高さに揃えるか", Order = 60)]
    [EnumComboBox]
    public HeightBasis HeightBasis { get => heightBasis; set => Set(ref heightBasis, value); }

    [Display(GroupName = "字幕の設定", Name = "自動で読み取る", Description = "ONにすると、エフェクトを付けたテキスト／ボイスの字幕のフォント・サイズ・行の高さ・基準位置をそのまま使う", Order = 90)]
    [ToggleSlider]
    public bool IsAuto { get => isAuto; set => Set(ref isAuto, value); }

    [Display(GroupName = "字幕の設定", Name = "フォント", Description = "テキスト（字幕）と同じフォントを選ぶ", Order = 100)]
    [ShowPropertyEditorWhen(nameof(IsAuto), false)]
    [FontComboBox]
    public string Font { get => font; set => Set(ref font, value); }

    [Display(GroupName = "字幕の設定", Name = "サイズ", Description = "テキスト（字幕）と同じサイズにする", Order = 110)]
    [ShowPropertyEditorWhen(nameof(IsAuto), false)]
    [AnimationSlider("F1", "px", 1, 200)]
    public Animation FontSize { get; } = new Animation(34, 1, 100000);

    [Display(GroupName = "字幕の設定", Name = "太字", Order = 120)]
    [ShowPropertyEditorWhen(nameof(IsAuto), false)]
    [ToggleSlider]
    public bool IsBold { get => isBold; set => Set(ref isBold, value); }

    [Display(GroupName = "字幕の設定", Name = "斜体", Order = 130)]
    [ShowPropertyEditorWhen(nameof(IsAuto), false)]
    [ToggleSlider]
    public bool IsItalic { get => isItalic; set => Set(ref isItalic, value); }

    [Display(GroupName = "字幕の設定", Name = "行の高さ", Description = "テキストの「行の高さ」と同じ値にする", Order = 140)]
    [ShowPropertyEditorWhen(nameof(IsAuto), false)]
    [AnimationSlider("F0", "%", 50, 200)]
    public Animation LineHeight { get; } = new Animation(100, 0, 100000);

    [Display(GroupName = "字幕の設定", Name = "基準位置（縦）", Description = "テキストの「基準位置」の縦方向（上・中央・下）に合わせる", Order = 150)]
    [ShowPropertyEditorWhen(nameof(IsAuto), false)]
    [EnumComboBox]
    public VerticalBase VerticalBase { get => verticalBase; set => Set(ref verticalBase, value); }

    public override IEnumerable<string> CreateExoVideoFilters(int keyFrameIndex, ExoOutputDescription exoOutputDescription) => [];

    public override IVideoEffectProcessor CreateVideoEffect(IGraphicsDevicesAndContext devices) => new JimakuBackgroundEffectProcessor(devices, this);

    protected override IEnumerable<IAnimatable> GetAnimatables() => [PaddingX, PaddingY, CornerRadius, FontSize, LineHeight];
}
