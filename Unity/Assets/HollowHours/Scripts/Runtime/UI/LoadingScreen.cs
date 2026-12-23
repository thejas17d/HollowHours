// Hollow Hours — loading screen + trial title card (GameHUD child, drawn above the black fade).
// Loading: while a networked scene load is in flight for this client — where you are going, a quiet tip (JP above EN)
// and a thin spinning ring. Title card: during a trial's opening black — house and rank, the trial's name, the objective.
using System.Collections.Generic;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Loop;
using HollowHours.Net;
using HollowHours.Trials;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

namespace HollowHours.UI
{
    public class LoadingScreen : MonoBehaviour
    {
        GameHUD _hud;
        CanvasGroup _group;
        Image _back, _spinner;
        RectTransform _loadBlock, _titleBlock;
        HText _destCaps, _destJP, _destEN, _tipLabel, _tipJP, _tipEN, _loadingCaps;
        HText _tHouse, _tTitleJP, _tTitleEN, _tObjJP, _tObjEN;
        Image _tRule;
        bool _loading; float _loadStart, _loadedAt = -1f, _alpha;
        string _destScene;
        NetworkManager _hooked;
        int _tip = -1;
        bool _titleShown; float _titleAt;
        int _mode; // 0 none, 1 loading, 2 trial title

        public static bool IsShowing { get; private set; }

        static readonly (string jp, string en)[] Tips =
        {
            ("倒れた仲間には、近づいてアクションを長押しすれば起こせる。", "Hold Action next to a downed teammate to bring them back up."),
            ("助け起こせるのは試練ごとに一度だけ。二度目に倒れたら終わりだ。", "Each survivor can be revived once per trial. The second fall is final."),
            ("しゃがめば足音は消える。走れば響く。", "Crouching is silent. Sprinting carries."),
            ("夜を越えるたびに、猶予は一日減る。ランタンを越えれば、減らない。", "Every night costs a day of Grace — unless you clear a Lantern."),
            ("猶予が尽きると、赤い光が降りてくる。", "When your Grace runs out, the red light comes down."),
            ("印は、越えた試練の証。物語は印で先へ進む。", "Seals mark the trials you have cleared. The story moves on with them."),
            ("ランタンは多数決で選ぶ。同数なら、ホストが決める。", "The group votes on a Lantern. The host breaks a tie."),
            ("試練の途中で抜けても、夜からは逃げられない。", "Leaving in the middle of a trial does not get you out of the night."),
            ("影になっても、仲間を見守り、一度だけ合図を送れる。", "As a Shade you can still watch the others — and point the way once."),
            ("右側をドラッグして視点を動かす。カメラボタンで一人称に切り替えられる。", "Drag the right side to look. The camera button switches to first person."),
            ("スティックを端まで倒し続けると走る。", "Hold the stick at its edge to sprint."),
            ("操作ボタンの位置と大きさは、設定で変えられる。", "You can move and resize the touch buttons in Settings."),
            ("暗い場所では、明かりが自分の居場所を知らせてしまう。", "In the dark, a light tells everyone where you are."),
            ("車の窓を叩くと警報が鳴る。音は狩人を呼ぶ。", "A smashed car window sets off its alarm. Noise draws the hunter."),
            ("迷ったら、目的は画面の上にある。", "If you lose the thread, the objective is at the top of the screen."),
        };

        public void Init(GameHUD hud)
        {
            _hud = hud;
            var rt = (RectTransform)transform;
            _group = gameObject.AddComponent<CanvasGroup>(); _group.alpha = 0f; _group.blocksRaycasts = false;
            _back = HudKit.Image(rt, "Back", new Color(0.012f, 0.012f, 0.016f, 1f));
            HudKit.Stretch(_back.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var vig = HudKit.Image(rt, "Vignette", new Color(0, 0, 0, 0.7f), HudKit.VignetteSprite);
            HudKit.Stretch(vig.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var safe = HudKit.Fill(rt, "Safe");
            safe.gameObject.AddComponent<SafeAreaFitter>().extraInset = new Vector2(90, 60);

            // ---- loading
            _loadBlock = HudKit.Fill(safe, "Load");
            _destCaps = HudKit.Caps(_loadBlock, "DestCaps", 24, TextAnchor.LowerLeft, HudKit.InkFaint, 30f);
            Pin(_destCaps.rect, new Vector2(0, 0.5f), new Vector2(0, 150), new Vector2(1400, 36), new Vector2(0, 0));
            _destJP = HudKit.Text(_loadBlock, "DestJP", 84, TextAnchor.LowerLeft, HudKit.Face.Serif, HudKit.Ink);
            Pin(_destJP.rect, new Vector2(0, 0.5f), new Vector2(-4, 40), new Vector2(1500, 110), new Vector2(0, 0));
            _destEN = HudKit.Caps(_loadBlock, "DestEN", 28, TextAnchor.UpperLeft, HudKit.InkDim, 34f);
            Pin(_destEN.rect, new Vector2(0, 0.5f), new Vector2(2, 20), new Vector2(1500, 40), new Vector2(0, 1));
            _tipLabel = HudKit.Caps(_loadBlock, "TipLabel", 22, TextAnchor.LowerLeft, HudKit.InkFaint, 22f);
            Pin(_tipLabel.rect, new Vector2(0, 0), new Vector2(0, 150), new Vector2(1200, 30), new Vector2(0, 0));
            _tipLabel.text = "ヒント  Tip";
            _tipJP = HudKit.Text(_loadBlock, "TipJP", 32, TextAnchor.LowerLeft, HudKit.Face.Sans, HudKit.Ink);
            Pin(_tipJP.rect, new Vector2(0, 0), new Vector2(0, 92), new Vector2(1450, 50), new Vector2(0, 0));
            _tipEN = HudKit.Text(_loadBlock, "TipEN", 26, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
            Pin(_tipEN.rect, new Vector2(0, 0), new Vector2(0, 86), new Vector2(1450, 70), new Vector2(0, 1));
            _spinner = HudKit.Image(_loadBlock, "Spinner", HudKit.Ink, HudKit.RingBoldSprite);
            _spinner.type = Image.Type.Filled; _spinner.fillMethod = Image.FillMethod.Radial360; _spinner.fillAmount = 0.22f;
            Pin(_spinner.rectTransform, new Vector2(1, 0), new Vector2(-30, 70), new Vector2(56, 56), new Vector2(0.5f, 0.5f));
            _loadingCaps = HudKit.Caps(_loadBlock, "LoadingCaps", 22, TextAnchor.MiddleRight, HudKit.InkDim, 26f);
            Pin(_loadingCaps.rect, new Vector2(1, 0), new Vector2(-80, 70), new Vector2(500, 34), new Vector2(1, 0.5f));
            _loadingCaps.text = "読み込み中  Loading";

            // ---- trial title card
            _titleBlock = HudKit.Fill(safe, "TrialTitle");
            _tHouse = HudKit.Caps(_titleBlock, "House", 26, TextAnchor.LowerCenter, HudKit.InkDim, 40f);
            Pin(_tHouse.rect, new Vector2(0.5f, 0.5f), new Vector2(0, 190), new Vector2(1600, 40), new Vector2(0.5f, 0));
            _tTitleJP = HudKit.Text(_titleBlock, "TitleJP", 120, TextAnchor.MiddleCenter, HudKit.Face.Serif, HudKit.Ink);
            Pin(_tTitleJP.rect, new Vector2(0.5f, 0.5f), new Vector2(0, 100), new Vector2(1800, 160), new Vector2(0.5f, 0.5f));
            _tTitleEN = HudKit.Caps(_titleBlock, "TitleEN", 30, TextAnchor.UpperCenter, HudKit.InkDim, 60f);
            Pin(_tTitleEN.rect, new Vector2(0.5f, 0.5f), new Vector2(0, 2), new Vector2(1600, 44), new Vector2(0.5f, 1));
            _tRule = HudKit.Rule(_titleBlock, "Rule", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -74), new Vector2(80, 3), HudKit.Accent);
            _tObjJP = HudKit.Text(_titleBlock, "ObjJP", 34, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Pin(_tObjJP.rect, new Vector2(0.5f, 0.5f), new Vector2(0, -104), new Vector2(1500, 50), new Vector2(0.5f, 1));
            _tObjEN = HudKit.Text(_titleBlock, "ObjEN", 26, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim);
            Pin(_tObjEN.rect, new Vector2(0.5f, 0.5f), new Vector2(0, -158), new Vector2(1500, 80), new Vector2(0.5f, 1));
            _titleBlock.gameObject.SetActive(false);
            gameObject.SetActive(true);
        }

        static void Pin(RectTransform r, Vector2 anchor, Vector2 pos, Vector2 size, Vector2 pivot)
        {
            r.anchorMin = r.anchorMax = anchor; r.pivot = pivot; r.anchoredPosition = pos; r.sizeDelta = size;
        }

        /// <summary>GameHUD.ResetForScene: the new gameplay scene's SceneNet has started.</summary>
        public void SceneStarted() { if (_loading) _loadedAt = Time.unscaledTime; _titleShown = false; }

        void Hook()
        {
            var nm = NetworkManager.Singleton;
            if (nm == _hooked) return;
            if (_hooked != null && _hooked.SceneManager != null) _hooked.SceneManager.OnSceneEvent -= OnSceneEvent;
            _hooked = null;
            if (nm != null && nm.IsListening && nm.SceneManager != null) { nm.SceneManager.OnSceneEvent += OnSceneEvent; _hooked = nm; }
        }

        void OnDestroy() { if (_hooked != null && _hooked.SceneManager != null) _hooked.SceneManager.OnSceneEvent -= OnSceneEvent; }

        void OnSceneEvent(SceneEvent e)
        {
            var nm = NetworkManager.Singleton;
            if (nm == null) return;
            if (e.SceneEventType == SceneEventType.Load && e.ClientId == nm.LocalClientId && e.LoadSceneMode == UnityEngine.SceneManagement.LoadSceneMode.Single)
                Begin(e.SceneName);
            else if (e.SceneEventType == SceneEventType.LoadEventCompleted && _loading && _loadedAt < 0f)
                _loadedAt = Time.unscaledTime + 1.5f; // SceneNet normally reports first; this is the fallback
        }

        /// <summary>Show the loading screen now (also used by the Title when it starts a session).</summary>
        public void Begin(string sceneName)
        {
            _loading = true; _loadStart = Time.unscaledTime; _loadedAt = -1f; _destScene = sceneName;
            _tip = (_tip + 1 + Random.Range(0, Tips.Length - 1)) % Tips.Length;
            _tipJP.text = Tips[_tip].jp; _tipEN.text = Tips[_tip].en;
            Describe(sceneName);
        }

        void Describe(string scene)
        {
            TrialDefinition def = null;
            foreach (var d in TrialRegistry.All)
                if (d != null && (TrialRegistry.SceneName(d) == scene || TrialRegistry.PlayableScene(d) == scene)) { def = d; break; }
            if (def != null)
            {
                _destCaps.text = $"{HouseInfo.JP(def.House)} {HouseInfo.Roman(def.Rank)}  ·  {def.House} {HouseInfo.Roman(def.Rank)}";
                _destJP.text = $"「{def.TitleJP}」";
                _destEN.text = def.TitleEN;
            }
            else if (SceneFlow.IsHub(scene))
            {
                var c = Campaign.Instance;
                _destCaps.text = c != null && c.IsSpawned && c.InHubLoop && !HollowHours.Story.StoryState.PrologueRunning && c.P != LoopPhase.Prologue
                    ? $"{c.Day.Value}日目  ·  Day {c.Day.Value}" : "";
                _destJP.text = "渋谷の路地"; _destEN.text = "A back alley, Shibuya";
            }
            else if (scene == SceneFlow.Title) { _destCaps.text = ""; _destJP.text = ""; _destEN.text = ""; }
            else { _destCaps.text = ""; _destJP.text = scene; _destEN.text = ""; }
        }

        void Update()
        {
            Hook();
            float now = Time.unscaledTime;
            // done loading: the scene started (or the fallback) and the fade has had a moment
            if (_loading && _loadedAt > 0f && now > _loadedAt + 0.35f) _loading = false;
            if (_loading && now - _loadStart > 45f) _loading = false; // never stick

            // trial title card during a trial's opening black
            var tc = TrialController.Active;
            float black = _hud != null ? _hud.BlackAlpha : 0f;
            bool title = !_loading && tc != null && tc.IsSpawned && !tc.Finished && tc.Elapsed < 8f && black > 0.6f;
            if (title && !_titleShown)
            {
                _titleShown = true; _titleAt = now;
                _tHouse.text = $"{tc.HouseJP} {HouseInfo.Roman(tc.Rank)}  ·  {tc.HouseEN} {HouseInfo.Roman(tc.Rank)}";
                _tTitleJP.text = $"「{tc.TitleJP}」"; _tTitleEN.text = tc.TitleEN;
                _tObjJP.text = tc.ObjectiveJP; _tObjEN.text = tc.ObjectiveEN;
            }
            if (title) { _tObjJP.text = tc.ObjectiveJP; _tObjEN.text = tc.ObjectiveEN; }

            float want = _loading ? 1f : title ? Mathf.Clamp01((black - 0.6f) / 0.35f) : 0f;
            _alpha = Mathf.MoveTowards(_alpha, want, Time.unscaledDeltaTime * (want > _alpha ? 4f : 1.6f));
            _group.alpha = _alpha;
            _group.blocksRaycasts = _alpha > 0.95f && _loading;
            IsShowing = _alpha > 0.01f;
            int desired = _loading ? 1 : title ? 2 : 0;
            if (desired != 0) _mode = desired;
            else if (_alpha <= 0f) _mode = 0;
            if (_loadBlock.gameObject.activeSelf != (_mode == 1)) _loadBlock.gameObject.SetActive(_mode == 1);
            if (_titleBlock.gameObject.activeSelf != (_mode == 2)) _titleBlock.gameObject.SetActive(_mode == 2);
            _back.enabled = _mode == 1; // the title card sits on the trial's own black fade
            if (_loading) _spinner.rectTransform.localRotation = Quaternion.Euler(0, 0, -now * 300f);
            if (title)
            {
                float age = now - _titleAt;
                _tRule.rectTransform.sizeDelta = new Vector2(Mathf.Lerp(0f, 80f, HudKit.EaseOut(age / 1.2f)), 3f);
                _tTitleJP.rect.localScale = Vector3.one * (1f + 0.03f * (1f - HudKit.EaseOut(age / 3f)));
            }
        }
    }
}
