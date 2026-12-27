using UnityEngine;
using UnityEngine.UI;

// 그리지 않는 raycast 전용 Graphic. scene-actors 소유. 화면에 아무것도 그리지 않으므로 UI 디자인은 바뀌지 않는다.
// 용도 1) 몬스터 타겟 영역: BattleMonster(=CardTarget) 자식으로 생성되어 3D 모델 bounds를 화면에 투영한 사각형을 덮는다.
//         기존 CardDrop(BattleView)/EventSystem/BattleMonster.OnPointerClick를 그대로 재사용한다(입력 경로 1개 → 이중 처리 없음).
// 용도 2) 표찰 블로커: 표찰 뒤로 클릭/드롭이 관통해 뒤 몬스터가 선택되지 않게 막는다(Scene 기반 모드에서만 켠다).
// UI 형제 순서(Monster_x < StagePlates < HandArea < BattleHud < BattleResult)상 표찰·손패·모달이 항상 먼저 맞는다.
[RequireComponent(typeof(RectTransform))]
public class CombatSceneTargetArea : Graphic
{
    [Tooltip("투영 사각형 여유(px, Canvas 로컬).")]
    public float padding = 8f;
    [Tooltip("이보다 작게 투영되면(멀리/화면 가장자리) 판정을 끈다(px).")]
    public float minSize = 12f;

    public bool Active { get; private set; }

    protected override void Awake()
    {
        base.Awake();
        color = new Color(0, 0, 0, 0);
    }

    protected override void OnPopulateMesh(VertexHelper vh) { vh.Clear(); }
    public override void SetMaterialDirty() { }
    public override void SetVerticesDirty() { }

    public void SetActive(bool on)
    {
        Active = on;
        if (raycastTarget != on) raycastTarget = on;
    }

    // 다른 부모의 RectTransform(표찰) 사각형을 그대로 덮는다. 회전 없는 UI 가정.
    public void MatchRect(RectTransform target)
    {
        RectTransform parent = rectTransform.parent as RectTransform;
        if (target == null || parent == null) { SetActive(false); return; }
        target.GetWorldCorners(corners);
        Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
        for (int i = 0; i < 4; i++)
        {
            Vector3 l = parent.InverseTransformPoint(corners[i]);
            min = Vector2.Min(min, l); max = Vector2.Max(max, l);
        }
        min -= Vector2.one * padding; max += Vector2.one * padding;
        if (max.x - min.x < 1f || max.y - min.y < 1f) { SetActive(false); return; }
        Place(parent, min, max);
        SetActive(true);
    }

    static readonly Vector3[] corners = new Vector3[4];

    void Place(RectTransform parent, Vector2 min, Vector2 max)
    {
        RectTransform r = rectTransform;
        // anchor를 부모 pivot 점에 두면 anchoredPosition = 부모 로컬 좌표.
        r.anchorMin = r.anchorMax = parent.pivot;
        r.pivot = new Vector2(0.5f, 0.5f);
        r.sizeDelta = max - min;
        r.anchoredPosition = (min + max) * 0.5f;
        r.localRotation = Quaternion.identity;
        r.localScale = Vector3.one;
        Vector3 lp = r.localPosition; lp.z = 0f; r.localPosition = lp;
    }

    // 월드 bounds 8모서리를 실제 카메라 화면 → 부모 rect 로컬로 투영해 사각형을 맞춘다.
    // 카메라 뒤 모서리가 있거나 화면과 겹치지 않거나 너무 작으면 판정을 끈다.
    public bool Fit(Camera cam, Bounds bounds)
    {
        RectTransform parent = rectTransform.parent as RectTransform;
        if (cam == null || parent == null || !cam.isActiveAndEnabled) { SetActive(false); return false; }
        Canvas root = canvas != null ? canvas.rootCanvas : null;
        Camera uiCam = root != null && root.renderMode != RenderMode.ScreenSpaceOverlay ? root.worldCamera : null;
        Rect pix = cam.pixelRect;
        float sx0 = float.MaxValue, sy0 = float.MaxValue, sx1 = float.MinValue, sy1 = float.MinValue;
        Vector3 c = bounds.center, e = bounds.extents;
        for (int i = 0; i < 8; i++)
        {
            Vector3 s = cam.WorldToScreenPoint(c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z));
            if (s.z <= cam.nearClipPlane) { SetActive(false); return false; }
            sx0 = Mathf.Min(sx0, s.x); sy0 = Mathf.Min(sy0, s.y); sx1 = Mathf.Max(sx1, s.x); sy1 = Mathf.Max(sy1, s.y);
        }
        // 화면 밖 부분은 잘라낸다(화면 밖으로 판정이 뻗지 않게).
        sx0 = Mathf.Max(sx0, pix.xMin); sy0 = Mathf.Max(sy0, pix.yMin);
        sx1 = Mathf.Min(sx1, pix.xMax); sy1 = Mathf.Min(sy1, pix.yMax);
        if (sx1 <= sx0 || sy1 <= sy0) { SetActive(false); return false; }
        Vector2 a, b;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, new Vector2(sx0, sy0), uiCam, out a)
            || !RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, new Vector2(sx1, sy1), uiCam, out b))
        { SetActive(false); return false; }
        Vector2 min = Vector2.Min(a, b) - Vector2.one * padding, max = Vector2.Max(a, b) + Vector2.one * padding;
        if (max.x - min.x < minSize || max.y - min.y < minSize) { SetActive(false); return false; }
        Place(parent, min, max);
        SetActive(true);
        return true;
    }
}
