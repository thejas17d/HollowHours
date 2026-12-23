// Hollow Hours — shared UI look (asset: Assets/HollowHours/UI/HHTheme.asset, built by PlayerBuilder).
// Quiet, grown-up, cinematic: off-white text on transparent black, thin rules, one accent red for danger/Grace.
// Any owner may reference the asset (e.g. GameHUD) or use the static colours below.
using TMPro;
using UnityEngine;

namespace HollowHours.UI
{
    [CreateAssetMenu(menuName = "Hollow Hours/UI Theme", fileName = "HHTheme")]
    public sealed class UITheme : ScriptableObject
    {
        public const string AssetPath = "Assets/HollowHours/UI/HHTheme.asset";

        // ---- palette (also as static values so code without the asset can match)
        public static readonly Color TextColor = new Color32(0xE8, 0xE6, 0xE1, 0xFF);
        public static readonly Color TextDimColor = new Color32(0xE8, 0xE6, 0xE1, 0x9C);
        public static readonly Color AccentColor = new Color32(0xC8, 0x28, 0x3A, 0xFF);
        public static readonly Color PanelColor = new Color(0f, 0f, 0f, 0.55f);
        public static readonly Color RuleColor = new Color(0.91f, 0.90f, 0.88f, 0.22f);

        [Header("Fonts (TMP dynamic SDF, full Japanese coverage)")]
        [Tooltip("Noto Sans JP — UI, prompts, body text.")] public TMP_FontAsset sans;
        [Tooltip("Noto Serif JP — titles, subtitle speaker names.")] public TMP_FontAsset serif;
        [Tooltip("Optional Noto Sans JP material with a soft drop shadow (in-world prompts over bright scenes).")] public Material sansShadow;

        [Header("Colours")]
        public Color text = TextColor;
        public Color textDim = TextDimColor;
        public Color accent = AccentColor;
        public Color panel = PanelColor;
        public Color rule = RuleColor;

        [Header("Sprites (procedural, white; tint with Image.color)")]
        public Sprite ring;        // thin ring
        public Sprite ringBold;    // thicker ring (hold progress, Filled/Radial360)
        public Sprite disc;        // anti-aliased filled circle
        public Sprite discSoft;    // filled circle with a soft edge (knob, glows)
        public Sprite glow;        // radial glow
        public Sprite pill;        // 9-sliced rounded capsule
        public Sprite fadeLeft;    // horizontal gradient: opaque right -> transparent left
        public Sprite vignette;    // full-screen menu backdrop vignette
        public Sprite tick;        // small tick mark
        public Sprite iconJump, iconCrouch, iconStand, iconTPP, iconFPP, iconPause, iconAction, iconHold;
        [Tooltip("Contextual Action icons (IInteractable.Anim): hand = generic use.")]
        public Sprite iconHand, iconPress, iconPull, iconPickUp, iconRevive, iconPush;

        public static UITheme Current { get; private set; }
        void OnEnable() { if (Current == null || !Current) Current = this; }
        void OnDisable() { if (Current == this) Current = null; }
    }
}
