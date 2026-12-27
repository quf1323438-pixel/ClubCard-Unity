using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// 기본 전투 구도 설치/적용/보고(composition-camera 소유). 실행은 PM 단독. UI/Light/커튼/손패는 건드리지 않는다.
//   Install()          : 편집 모드. WorldView 오브젝트에 CombatComposition 추가/재사용 + 연결. 씬 저장 안 함(dirty만).
//   ApplyLive(respawn) : Play 중. Inspector 값 즉시 반영(카메라·무대 재생성). respawn=true면 모델 재생성(크기 반영).
//   Report()           : Play 중. 배우 발/머리 화면 px, 접지 오차, 인접 간격, 벽/앞끝 단면, 빈 픽셀.
//   SetEnabled(on)     : Play 중 before/after 비교(off = 기존 구도).
public static class CompositionSetup
{
    [MenuItem("Tools/Combat3D/Composition/Install (active scene)")]
    public static void InstallMenu() { Debug.Log(Install()); }
    [MenuItem("Tools/Combat3D/Composition/Apply Live (Play)")]
    public static void ApplyMenu() { Debug.Log(ApplyLive(true)); }
    [MenuItem("Tools/Combat3D/Composition/Report (Play)")]
    public static void ReportMenu() { Debug.Log(Report()); }

    public static string Install()
    {
        if (Application.isPlaying) throw new System.Exception("Play 중에는 설치하지 않습니다.");
        CombatWorldView world = Object.FindAnyObjectByType<CombatWorldView>(FindObjectsInactive.Include);
        if (world == null) throw new System.Exception("CombatWorldView 없음");
        CombatComposition comp = world.GetComponent<CombatComposition>();
        string log = comp == null ? "CombatComposition 추가" : "기존 CombatComposition 재사용";
        if (comp == null) comp = Undo.AddComponent<CombatComposition>(world.gameObject);
        Undo.RecordObject(comp, "Link Composition");
        if (comp.director == null) comp.director = Object.FindAnyObjectByType<CombatPresentationDirector>(FindObjectsInactive.Include);
        EditorUtility.SetDirty(comp);
        Undo.RecordObject(world, "Link Composition");
        world.composition = comp;
        EditorUtility.SetDirty(world);
        EditorSceneManager.MarkSceneDirty(world.gameObject.scene);
        return log + " / director=" + (comp.director != null) + " / environment=" + (world.environment != null) + " (씬 저장 안 함)";
    }

    public static string SetEnabled(bool on)
    {
        CombatWorldView world = Object.FindAnyObjectByType<CombatWorldView>();
        if (world == null || world.composition == null) return "composition 없음";
        world.composition.enabled = on;
        if (!on && world.environment != null)
        {
            // 기존 구도 값 복원(필드 기본값 = 설치 전 테스트값).
            CombatStageEnvironment env = world.environment;
            env.cameraPosition = new Vector3(0, 1.6f, -10f); env.cameraEuler = new Vector3(4f, 0, 0); env.cameraFov = 30f;
            env.wallGap = 4f; env.useApron = false; env.frameYOffset = 0f;
            if (world.composition.director != null) world.composition.director.closeupExtraPitch = 0f;
        }
        return Respawn(world, "composition " + (on ? "ON" : "OFF(기존)"));
    }

    public static string ApplyLive(bool respawn)
    {
        if (!Application.isPlaying) return "Play 중에만(미실행).";
        CombatWorldView world = Object.FindAnyObjectByType<CombatWorldView>();
        if (world == null || world.composition == null) return "WorldView/composition 없음 → Install 먼저";
        world.composition.Apply(world, world.environment);
        if (respawn) return Respawn(world, "ApplyLive");
        if (world.environment != null) world.environment.Rebuild();
        world.ResetCamera();
        return "ApplyLive(무대/카메라만, 모델 크기는 respawn 필요)\n" + Report();
    }

    // WorldView 재활성 = Unbind(모델 제거) → Apply → Bind → 환경 Build → 카메라. 다음 LateUpdate에 모델 재생성.
    static string Respawn(CombatWorldView world, string tag)
    {
        if (world.environment != null) world.environment.Clear();
        world.enabled = false;
        world.enabled = true;
        return tag + ": 재생성 요청(다음 프레임 모델 생성). 1프레임 뒤 Report() 호출.";
    }

    public static string Report()
    {
        if (!Application.isPlaying) return "Play 중에만(미실행).";
        CombatWorldView world = Object.FindAnyObjectByType<CombatWorldView>();
        if (world == null || world.Camera == null) return "WorldView 없음";
        Camera cam = world.Camera;
        CombatStageEnvironment env = world.environment;
        CombatComposition comp = world.composition;
        float floorY = env != null && env.IsBuilt ? env.FloorWorldY : (world.worldRoot != null ? world.worldRoot.position.y : 0f) + world.groundY;
        StringBuilder sb = new StringBuilder("=== Composition.Report (px = 1920×1080, 위=0) ===\n");
        sb.AppendLine("composition=" + (comp != null && comp.Active) + " cam local=" + world.basePosition + " euler=" + world.baseEuler + " fov=" + world.baseFov);
        var xs = new System.Collections.Generic.List<Vector2>(); // (left,right) px
        world.ForEachActor(a =>
        {
            if (!a.gameObject.activeInHierarchy) return;
            Bounds b = a.WorldBounds();
            Vector2 foot = Px(cam, a.FootAnchor.position), head = Px(cam, a.HeadAnchor.position);
            Vector2 top = Px(cam, new Vector3(b.center.x, b.max.y, b.center.z));
            Vector2 l = Px(cam, new Vector3(b.min.x, b.center.y, b.center.z)), r = Px(cam, new Vector3(b.max.x, b.center.y, b.center.z));
            xs.Add(new Vector2(l.x, r.x));
            Vector3 home = world.worldRoot != null ? world.worldRoot.InverseTransformPoint(a.Home) : a.Home;
            sb.AppendLine((a.IsPlayer ? "P " : "M ") + a.name + " scale=" + a.transform.localScale.x.ToString("0.00") +
                " homeLocal=" + home.ToString("0.00") + " footPx=" + foot.ToString("0") + " head2mPx=" + head.y.ToString("0") +
                " meshTopPx=" + top.y.ToString("0") + " widthPx=" + (r.x - l.x).ToString("0") +
                " 접지(min.y-floor)=" + (b.min.y - floorY).ToString("+0.000;-0.000") + "m");
        });
        xs.Sort((p, q) => p.x.CompareTo(q.x));
        for (int i = 1; i < xs.Count; i++) sb.AppendLine("간격 " + (i - 1) + "→" + i + ": " + (xs[i].x - xs[i - 1].y).ToString("0") + "px (음수=겹침)");
        if (env != null && env.IsBuilt && world.worldRoot != null)
        {
            Transform root = world.worldRoot;
            float actorZ = comp != null && comp.Active && comp.fixActorDepth ? comp.actorPlaneZ : env.ActorZoneLocal.center.z;
            sb.AppendLine("벽 z=" + env.WallLocalZ.ToString("0.00") + " (배우 뒤 " + (env.WallLocalZ - actorZ).ToString("0.00") + "m) 벽바닥선 y=" +
                Px(cam, root.TransformPoint(new Vector3(0, env.FloorLocalY, env.WallLocalZ))).y.ToString("0") + "px");
            if (env.useApron)
                sb.AppendLine("무대앞끝 y=" + Px(cam, root.TransformPoint(new Vector3(0, env.FloorLocalY, actorZ - env.apronDepth))).y.ToString("0") + "px (그 아래 앞면)");
            float worst;
            sb.AppendLine(env.ValidateCoverage(out worst));
        }
        sb.AppendLine("기준: 발≈690 / 2m머리≈327 이면 HP·의도 표찰이 기존 화면 위치. meshTop < 327이면 의도 표찰과 겹칠 수 있음.");
        return sb.ToString();
    }

    static Vector2 Px(Camera cam, Vector3 w)
    {
        Vector3 v = cam.WorldToViewportPoint(w);
        return new Vector2(v.x * 1920f, (1f - v.y) * 1080f);
    }
}
