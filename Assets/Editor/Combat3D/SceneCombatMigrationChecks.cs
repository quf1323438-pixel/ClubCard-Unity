using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// Scene 기반 전투 이행 검사(scene-stage 작성, PM 실행, Play 중 전투 화면에서). 읽기 전용:
// 전투 수치·덱·턴은 바꾸지 않는다. Raycasts()의 클릭 검사만 SelectedTarget을 바꿨다가 원래 값으로 되돌린다.
public static class SceneCombatMigrationChecks
{
    [MenuItem("Tools/Combat3D/Scene Combat/Check Runtime Structure (Play)")]
    public static void RuntimeStructureMenu() { Debug.Log(RuntimeStructure()); }

    [MenuItem("Tools/Combat3D/Scene Combat/Check Raycasts (Play)")]
    public static void RaycastsMenu() { Debug.Log(Raycasts()); }

    class Report
    {
        readonly StringBuilder sb = new StringBuilder();
        int fail, warn;
        public Report(string title) { sb.AppendLine("[SceneCombatMigrationChecks] " + title); }
        public void Check(bool ok, string what) { if (!ok) fail++; sb.AppendLine((ok ? "PASS " : "FAIL ") + what); }
        public void Warn(string what) { warn++; sb.AppendLine("WARN " + what); }
        public void Info(string what) { sb.AppendLine("     " + what); }
        public string Done() { sb.Insert(0, (fail == 0 ? "RESULT PASS" : "RESULT FAIL(" + fail + ")") + " warn=" + warn + "\n"); return sb.ToString(); }
    }

    // CombatWorldView의 private bindings(읽기만).
    struct Bind { public BattleActorView view; public CombatActor3D actor; public int slotIndex; public CombatSceneTargetArea area; }

    static List<Bind> Bindings(CombatWorldView world)
    {
        var list = new List<Bind>();
        FieldInfo f = typeof(CombatWorldView).GetField("bindings", BindingFlags.NonPublic | BindingFlags.Instance);
        IList raw = f != null ? f.GetValue(world) as IList : null;
        if (raw == null) return list;
        foreach (object o in raw)
        {
            if (o == null) continue;
            System.Type t = o.GetType();
            var b = new Bind
            {
                view = t.GetField("view")?.GetValue(o) as BattleActorView,
                actor = t.GetField("actor")?.GetValue(o) as CombatActor3D,
                area = t.GetField("area")?.GetValue(o) as CombatSceneTargetArea,
            };
            object si = t.GetField("slotIndex")?.GetValue(o);
            b.slotIndex = si is int ? (int)si : -1;
            list.Add(b);
        }
        return list;
    }

    static bool Alive(Bind b)
    {
        if (b.view == null) return false;
        if (b.view.IsPlayer) return true;
        return b.view.monster != null && b.view.monster.health > 0 && b.view.monster.gameObject.activeInHierarchy;
    }

    // ───────── 구조 ─────────
    public static string RuntimeStructure()
    {
        var r = new Report("RuntimeStructure");
        if (!Application.isPlaying) { r.Check(false, "Play 중 전투 화면에서 실행해야 함"); return r.Done(); }
        CombatWorldView world = Object.FindAnyObjectByType<CombatWorldView>();
        r.Check(world != null && world.isActiveAndEnabled, "CombatWorldView 활성");
        if (world == null) return r.Done();
        r.Check(world.SceneBased, "WorldView.SceneBased");
        CombatSceneRig rig = world.sceneRig;
        if (rig == null) return r.Done();

        Camera cam = rig.battleCamera;
        r.Check(cam != null && cam.isActiveAndEnabled, "BattleCamera 활성");
        if (cam != null)
        {
            r.Check(cam.targetTexture == null, "BattleCamera targetTexture=null(직접 출력)");
            r.Check(world.Camera == cam, "WorldView.Camera == rig.battleCamera");
            r.Check((cam.cullingMask & rig.StageMask) != 0, "BattleCamera가 stageLayer 렌더");
        }
        int rtCount = 0;
        foreach (RenderTexture t in Resources.FindObjectsOfTypeAll<RenderTexture>()) if (t != null && t.name == "Combat3D_RT") rtCount++;
        r.Check(rtCount == 0, "Combat3D_RT 개수 0 (실제 " + rtCount + ")");
        r.Check(world.worldImage == null || !world.worldImage.isActiveAndEnabled, "RawImage(worldImage) 꺼짐");

        Camera bg = rig.backgroundCamera;
        if (bg == null) r.Warn("backgroundCamera 미연결");
        else
        {
            if (rig.disableBackgroundInBattle) r.Check(!bg.enabled, "Main(background) 카메라 전투 중 off");
            r.Check((bg.cullingMask & rig.StageMask) == 0, "Main 카메라 mask에 stageLayer 없음");
        }
        int directCams = 0;
        foreach (Camera c in Camera.allCameras) if (c.targetTexture == null) directCams++;
        r.Check(directCams == 1, "화면 직접 출력 카메라 1개 (실제 " + directCams + ")");

        CombatStageEnvironment env = world.environment;
        r.Check(env != null && env.SceneBased, "Environment Scene 모드");
        Transform stage = env != null ? env.Container : null;
        r.Check(stage != null && stage.name == CombatStageEnvironment.BakedStageName && stage.parent == rig.stageRoot, "저장 무대 " + CombatStageEnvironment.BakedStageName + " (Stage 아래)");
        if (stage != null)
        {
            r.Check(stage.gameObject.activeInHierarchy, "저장 무대 표시");
            r.Check(stage.gameObject.hideFlags == HideFlags.None && stage.gameObject.scene.IsValid(), "저장 무대 hideFlags 없음(씬 저장물)");
            r.Check(GameObject.Find("CombatStageEnvironment_Runtime") == null, "런타임 생성 무대 없음");
            Transform apron = stage.Find("ApronFace");
            if (apron != null)
            {
                Renderer ar = apron.GetComponent<Renderer>();
                r.Check(ar != null && !ar.HasPropertyBlock() && ar.sharedMaterial != null && AssetDatabase.Contains(ar.sharedMaterial), "ApronFace 저장 재질 asset 사용, MPB 없음");
            }
        }

        int previewOn = 0;
        foreach (CombatSceneActorSlot s in Object.FindObjectsByType<CombatSceneActorSlot>(FindObjectsSortMode.None))
            if (s.preview != null && s.preview.gameObject.activeInHierarchy) { previewOn++; r.Info("프리뷰 켜짐: " + s.name); }
        r.Check(previewOn == 0, "Edit 프리뷰 전부 off (켜짐 " + previewOn + ")");

        int spots = 0, dirs = 0;
        foreach (Light l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
        {
            if (!l.isActiveAndEnabled || (l.cullingMask & rig.StageMask) == 0) continue;
            if (l.type == LightType.Directional) dirs++; else spots++;
        }
        r.Check(spots <= 3, "stageLayer 비추는 spot/point 수 ≤3 (실제 " + spots + ")");
        r.Check(dirs <= 1, "stageLayer 비추는 directional ≤1 (실제 " + dirs + ")");

        List<Bind> binds = Bindings(world);
        r.Check(binds.Count > 0, "배우 binding 존재 (" + binds.Count + ")");
        foreach (Bind b in binds)
        {
            string id = b.view != null ? b.view.name : "(view 없음)";
            if (b.view == null || b.actor == null)
            {
                // 살아 있는 활성 binding만 actor 필수. 비활성 슬롯(웨이브 미사용)·사망(death delay 후)은 actor 없음 정상.
                if (Alive(b)) r.Check(false, id + " actor 연결(살아 있는 활성 binding)");
                else r.Info(id + " 비활성/사망 → actor 없음 정상");
                continue;
            }
            r.Check(b.actor.ActorId == b.view.ActorId && b.actor.Life == b.view.Life, id + " ActorId/life 일치 (" + b.actor.ActorId + "/" + b.actor.Life + ")");
            if (!Alive(b)) { r.Info(id + " 사망/비활성 → 위치 검사 생략"); continue; }
            Transform spawn = rig.GetSpawn(b.view.IsPlayer, b.slotIndex);
            if (spawn == null) { r.Check(false, id + " spawn 없음 (slot " + b.slotIndex + ")"); continue; }
            Vector3 p; Quaternion q; float sc;
            CombatSceneActorSlot.WorldPose(spawn, out p, out q, out sc);
            float d = Vector3.Distance(b.actor.transform.position - b.actor.Offset, p);
            r.Check(d < 0.05f, id + " 위치 == " + spawn.name + " WorldPose (차 " + d.ToString("0.000") + "m, Offset " + b.actor.Offset + ", Home " + b.actor.Home + ")");
            float ang = Quaternion.Angle(b.actor.transform.rotation, q);
            if (ang > 1f) r.Warn(id + " 회전 차 " + ang.ToString("0.0") + "° (모델 yaw 보정 여부 확인)");
            float ls = Mathf.Abs(b.actor.transform.lossyScale.y);
            if (Mathf.Abs(ls - sc) > 0.01f) r.Warn(id + " scale " + ls.ToString("0.000") + " vs spawn " + sc.ToString("0.000"));
        }
        if (cam != null)
        {
            float dp = Vector3.Distance(cam.transform.position, rig.HomePosition);
            r.Info("카메라 Home 대비 위치차 " + dp.ToString("0.000") + " FOV " + cam.fieldOfView.ToString("0.0") + "/" + rig.HomeFov.ToString("0.0") + " (연출 중이 아니면 0이어야 함)");
        }
        return r.Done();
    }

    // ───────── 입력 ─────────
    public static string Raycasts()
    {
        var r = new Report("Raycasts");
        if (!Application.isPlaying) { r.Check(false, "Play 중 전투 화면에서 실행해야 함"); return r.Done(); }
        EventSystem es = EventSystem.current;
        CombatWorldView world = Object.FindAnyObjectByType<CombatWorldView>();
        r.Check(es != null, "EventSystem 존재");
        r.Check(world != null && world.SceneBased, "WorldView Scene 기반");
        if (es == null || world == null) return r.Done();

        var hits = new List<RaycastResult>();
        foreach (Bind b in Bindings(world))
        {
            if (b.view == null || b.view.IsPlayer || !Alive(b)) continue;
            BattleMonster m = b.view.monster;
            string id = b.view.name;

            // 1) 투명 타겟 영역 안에서 BattleMonster에 도달하는 점 탐색
            if (b.area == null || !b.area.Active) { r.Check(false, id + " 타겟 영역 활성"); continue; }
            Rect sr = ScreenRect(b.area.rectTransform);
            Vector2 found = Vector2.zero; bool ok = false; string firstTop = "-";
            for (int gy = 0; gy < 7 && !ok; gy++)
                for (int gx = 0; gx < 7 && !ok; gx++)
                {
                    Vector2 pt = new Vector2(Mathf.Lerp(sr.xMin, sr.xMax, (gx + 0.5f) / 7f), Mathf.Lerp(sr.yMin, sr.yMax, (gy + 0.5f) / 7f));
                    GameObject top = TopHit(es, pt, hits);
                    if (gx == 3 && gy == 3) firstTop = top != null ? Path(top) : "(없음)";
                    if (top != null && top.GetComponentInParent<BattleMonster>() == m) { found = pt; ok = true; }
                }
            r.Check(ok, id + " 타겟 영역 → BattleMonster 도달 (영역 " + sr + (ok ? " 점 " + found : " 중앙 top=" + firstTop) + ")");

            // 2) 표찰 중심은 CardTarget으로 관통하지 않아야 함
            CheckPlate(r, es, hits, b.view.intentPlate, id + " intent 표찰");
            CheckPlate(r, es, hits, b.view.infoPlate, id + " info 표찰");

            // 3) 실제 클릭 1회 → SelectedTarget == m (원래 선택 복구)
            if (ok && m.battle != null)
            {
                CardTarget prev = m.battle.SelectedTarget;
                GameObject top = TopHit(es, found, hits);
                var ped = new PointerEventData(es) { position = found, button = PointerEventData.InputButton.Left, clickCount = 1 };
                if (hits.Count > 0) ped.pointerCurrentRaycast = hits[0];
                m.battle.SelectedTarget = null;
                GameObject handler = ExecuteEvents.ExecuteHierarchy(top, ped, ExecuteEvents.pointerClickHandler);
                bool sel = m.battle.SelectedTarget == m;
                r.Check(sel && handler != null && handler.GetComponent<BattleMonster>() == m, id + " 클릭 1회 → 선택 일치 (handler " + (handler != null ? handler.name : "없음") + ")");
                m.battle.SelectedTarget = prev;
            }
        }
        return r.Done();
    }

    static void CheckPlate(Report r, EventSystem es, List<RaycastResult> hits, RectTransform plate, string what)
    {
        if (plate == null || !plate.gameObject.activeInHierarchy) { r.Info(what + " 비활성 → 생략"); return; }
        Rect sr = ScreenRect(plate);
        GameObject top = TopHit(es, sr.center, hits);
        CardTarget t = top != null ? top.GetComponentInParent<CardTarget>() : null;
        r.Check(t == null, what + " 중심이 CardTarget 관통 안 함 (top=" + (top != null ? Path(top) : "(없음)") + ")");
    }

    static GameObject TopHit(EventSystem es, Vector2 screen, List<RaycastResult> hits)
    {
        hits.Clear();
        es.RaycastAll(new PointerEventData(es) { position = screen }, hits);
        return hits.Count > 0 ? hits[0].gameObject : null;
    }

    static Rect ScreenRect(RectTransform rt)
    {
        Canvas c = rt.GetComponentInParent<Canvas>();
        Camera cam = c != null && c.rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay ? c.rootCanvas.worldCamera : null;
        Vector3[] w = new Vector3[4];
        rt.GetWorldCorners(w);
        Vector2 a = RectTransformUtility.WorldToScreenPoint(cam, w[0]), b = RectTransformUtility.WorldToScreenPoint(cam, w[2]);
        return Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
    }

    static string Path(GameObject go)
    {
        string p = go.name;
        for (Transform t = go.transform.parent; t != null && p.Length < 120; t = t.parent) p = t.name + "/" + p;
        return p;
    }
}
