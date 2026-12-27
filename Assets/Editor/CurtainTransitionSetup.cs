#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEditor;
using UnityEditor.SceneManagement;

// 활성 씬에 전환 커튼(CurtainTransition)을 설치/검사하는 편집기 도구. PM 전용.
// - 씬 루트에 새 "CurtainTransitionRoot"만 만든다. 기존 지도/전투/Frontend 오브젝트는 수정·이동하지 않는다.
// - 씬은 저장하지 않는다(dirty 표시만). Ctrl+Z로 되돌릴 수 있다. 이미 있으면 중단(중복 설치 방지).
// - 아트: Alembic 패키지가 없어 .abc 커튼(SM Prop Stage Curtain1/2.abc)은 쓰지 않는다. 기존 2D
//   Curtain_Left/Right_Flat.png(일반 Texture 임포트, 임포트 설정 변경 없이 RawImage)에서 완전 불투명 주름 열만
//   uvRect로 잘라 한쪽 패널당 세로 띠 3개로 이어 붙인다(원본의 묶인 곡선 실루엣은 쓰지 않음 — 닫힘 가림 우선).
public static class CurtainTransitionSetup
{
    public const string RootName = "CurtainTransitionRoot";
    // HUD(카드 hover 100) 위, HUD 모달·설정(500)/결과 창(600) 아래. Frontend 캔버스(10)·지도(0) 위.
    public const int SortingOrder = 450;
    const string LeftPath = "Assets/Art/BattleUI/Decor/Curtain_Left_Flat.png";
    const string RightPath = "Assets/Art/BattleUI/Decor/Curtain_Right_Flat.png";
    // 960×3240 원본에서 알파 ≥0.98인 열(20px 간격 표본): 왼쪽 x0~392, 오른쪽 x567~959. 가장자리 1%를 안쪽으로.
    static readonly Rect LeftUv = new Rect(0.005f, 0f, 0.40f, 1f);
    static readonly Rect RightUv = new Rect(0.595f, 0f, 0.40f, 1f);
    const int StripsPerPanel = 3;
    static readonly Color BackingColor = new Color(0.12f, 0.02f, 0.03f, 0f);

    [MenuItem("Tools/Spellbound/Curtain Transition/Install In Active Scene")]
    public static void Install()
    {
        if (Application.isPlaying) throw new System.Exception("Play를 먼저 멈추세요.");
        if (Object.FindAnyObjectByType<CurtainTransition>(FindObjectsInactive.Include) != null || GameObject.Find(RootName) != null)
            throw new System.Exception("CurtainTransition이 이미 설치돼 있습니다. 중복 설치하지 않습니다.");
        Texture2D left = AssetDatabase.LoadAssetAtPath<Texture2D>(LeftPath);
        Texture2D right = AssetDatabase.LoadAssetAtPath<Texture2D>(RightPath);
        if (left == null || right == null) Debug.LogWarning("[Curtain] 커튼 텍스처를 찾지 못해 단색 패널로 설치합니다.");

        var root = new GameObject(RootName, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster), typeof(CanvasGroup));
        Undo.RegisterCreatedObjectUndo(root, "Install Curtain Transition");
        var canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = SortingOrder;
        var scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
        var group = root.GetComponent<CanvasGroup>();
        group.blocksRaycasts = false; // 대기 중 입력 통과. 전환 중에만 CurtainTransition이 켠다.
        group.interactable = false;

        RectTransform visual = Stretch("Visual", root.transform);
        var backingImage = visual.gameObject.AddComponent<Image>();
        backingImage.color = BackingColor;
        backingImage.raycastTarget = true; // 전환 중 뒤쪽 카드/버튼 차단

        RectTransform leftPanel = Stretch("CurtainLeft", visual);
        RectTransform rightPanel = Stretch("CurtainRight", visual);
        AddStrips(leftPanel, left, LeftUv);
        AddStrips(rightPanel, right, RightUv);
        visual.gameObject.SetActive(false);

        var curtain = root.AddComponent<CurtainTransition>();
        curtain.visualRoot = visual;
        curtain.curtainLeft = leftPanel;
        curtain.curtainRight = rightPanel;
        curtain.backing = backingImage;
        curtain.inputBlocker = group;

        EditorSceneManager.MarkSceneDirty(root.scene);
        Selection.activeGameObject = root;
        Debug.Log("[Curtain] 설치 완료(저장 안 함). 검사: Tools/Spellbound/Curtain Transition/Check. 결과 확인 후 PM이 씬 저장.");
        foreach (string line in Check()) Debug.Log("[Curtain] " + line);
    }

    [MenuItem("Tools/Spellbound/Curtain Transition/Remove From Active Scene")]
    public static void Remove()
    {
        if (Application.isPlaying) throw new System.Exception("Play를 먼저 멈추세요.");
        var curtain = Object.FindAnyObjectByType<CurtainTransition>(FindObjectsInactive.Include);
        if (curtain == null) { Debug.Log("[Curtain] 설치된 커튼 없음."); return; }
        var scene = curtain.gameObject.scene;
        Undo.DestroyObjectImmediate(curtain.gameObject);
        EditorSceneManager.MarkSceneDirty(scene);
        Debug.Log("[Curtain] 제거(저장 안 함). 커튼이 없으면 모든 전환은 기존처럼 즉시 실행된다.");
    }

    [MenuItem("Tools/Spellbound/Curtain Transition/Check")]
    public static void CheckMenu()
    {
        foreach (string line in Check()) Debug.Log("[Curtain] " + line);
    }

    // 정적 설치 검사(편집/Play 모두). "FAIL"로 시작하는 줄이 없으면 통과. 실제 ON 비동기 동작 검사는 PM의 Play 검사에서.
    public static List<string> Check()
    {
        var lines = new List<string>();
        var all = Object.FindObjectsByType<CurtainTransition>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        if (all.Length != 1) { lines.Add("FAIL CurtainTransition 개수 " + all.Length + " (1개여야 함)"); if (all.Length == 0) return lines; }
        CurtainTransition c = all[0];
        Add(lines, c.gameObject.activeInHierarchy, "root 활성(전역 활성 root)");
        Add(lines, c.transform.parent == null, "씬 루트에 있음(BattleView/Frontend root 밖)");
        var stage = Object.FindAnyObjectByType<StageManager>(FindObjectsInactive.Include);
        if (stage != null)
        {
            if (stage.battleView != null) Add(lines, !c.transform.IsChildOf(stage.battleView.transform), "BattleView 밖");
            if (stage.mapView != null) Add(lines, !c.transform.IsChildOf(stage.mapView.transform), "MapView 밖");
        }
        var front = Object.FindAnyObjectByType<FrontendController>(FindObjectsInactive.Include);
        if (front != null && front.root != null) Add(lines, !c.transform.IsChildOf(front.root.transform), "Frontend root 밖");
        var canvas = c.GetComponent<Canvas>();
        Add(lines, canvas != null && canvas.renderMode == RenderMode.ScreenSpaceOverlay, "Overlay Canvas");
        if (canvas != null)
        {
            Add(lines, canvas.sortingOrder > 100, "sortingOrder " + canvas.sortingOrder + " > 카드 hover 100 (HUD 가림)");
            Add(lines, canvas.sortingOrder < 500, "sortingOrder " + canvas.sortingOrder + " < 모달·설정 500 (설정보다 무조건 높지 않음)");
        }
        Add(lines, c.GetComponent<GraphicRaycaster>() != null, "GraphicRaycaster(입력 차단)");
        Add(lines, c.inputBlocker != null && c.inputBlocker.blocksRaycasts == CurtainTransition.IsBusyAny, "대기 중 입력 통과 / 전환 중 차단");
        Add(lines, c.visualRoot != null && c.curtainLeft != null && c.curtainRight != null && c.backing != null, "참조 연결");
        Add(lines, c.panelWidth > 0.5f, "좌우 패널 중앙 겹침(panelWidth > 0.5)");
        Add(lines, c.backing == null || c.backing.raycastTarget, "Backing raycastTarget");
        Add(lines, c.maxTransitionSeconds > c.closeSeconds + c.holdClosedSeconds + c.settleSeconds + c.openSeconds + 0.5f,
            "timeout 상한이 정상 전환 길이+0.5초보다 김");
        if (c.curtainLeft != null)
        {
            var raw = c.curtainLeft.GetComponentInChildren<RawImage>(true);
            lines.Add((raw != null && raw.texture != null ? "OK " : "WARN ") + "커튼 텍스처 " + (raw != null && raw.texture != null ? raw.texture.name : "없음(단색 fallback)"));
        }
        lines.Add("INFO Alembic 패키지 " + (AlembicInstalled() ? "있음(.abc 미사용, 2D fallback 유지)" : "없음 → 2D 커튼 fallback"));
        lines.Add("INFO GlobalDisable=" + CurtainTransition.GlobalDisable + " (동기 회귀 검사만 true)");
        return lines;
    }

    static bool AlembicInstalled()
    {
        return System.IO.File.Exists("Packages/manifest.json") &&
               System.IO.File.ReadAllText("Packages/manifest.json").Contains("com.unity.formats.alembic");
    }

    static void Add(List<string> lines, bool ok, string what)
    {
        lines.Add((ok ? "OK " : "FAIL ") + what);
    }

    static RectTransform Stretch(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        return rect;
    }

    static void AddStrips(RectTransform panel, Texture2D texture, Rect uv)
    {
        for (int i = 0; i < StripsPerPanel; i++)
        {
            RectTransform strip = Stretch("Strip" + i, panel);
            // 이웃 띠와 0.5% 겹쳐 띠 사이 틈이 보이지 않게.
            strip.anchorMin = new Vector2(Mathf.Max(0f, (float)i / StripsPerPanel - 0.005f), 0f);
            strip.anchorMax = new Vector2(Mathf.Min(1f, (float)(i + 1) / StripsPerPanel + 0.005f), 1f);
            var raw = strip.gameObject.AddComponent<RawImage>();
            raw.raycastTarget = false;
            if (texture != null) { raw.texture = texture; raw.uvRect = uv; raw.color = Color.white; }
            else raw.color = new Color(0.42f, 0.08f, 0.1f, 1f);
        }
    }
}
#endif
