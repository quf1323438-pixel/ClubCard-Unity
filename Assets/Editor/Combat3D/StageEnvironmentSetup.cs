using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// CombatStageEnvironment 설치·검증 도구(stage-environment 소유). 실행은 PM 단독.
// Install(): 활성 씬의 CombatWorldView 오브젝트에 CombatStageEnvironment를 "추가/재사용"하고 참조를 연결한다.
//   - 기존 컴포넌트가 있으면 삭제·재생성하지 않고 그대로 갱신한다(GUID/참조 유지). 씬은 저장하지 않고 dirty만 표시.
//   - 지오메트리는 만들지 않는다(Play에서 WorldView.OnEnable → Build()가 1회 생성, 이후 재사용).
//   - Light: rig 아래 "Combat3D Key Light"가 있으면 키로 연결, 없으면 런타임 생성에 맡긴다. fill은 만들지 않는다.
// Validate(): Play 중에만. 빈 픽셀 비율(기본+합성 클로즈업)과 접지/레이어/Light 수치 보고.
public static class StageEnvironmentSetup
{
    const string StagePrefabPath = "Assets/Art/Combat3D/Generated/Stage/Stage.prefab";
    const string KeyLightName = "Combat3D Key Light";

    [MenuItem("Tools/Combat3D/Stage Environment/Install (active scene)")]
    public static void InstallMenu() { Debug.Log(Install()); }

    public static string Install()
    {
        if (Application.isPlaying) throw new System.Exception("Play 중에는 설치하지 않습니다(씬 변경이 저장되지 않음).");
        CombatWorldView world = Object.FindAnyObjectByType<CombatWorldView>(FindObjectsInactive.Include);
        if (world == null) throw new System.Exception("CombatWorldView 없음 — 먼저 Install Presentation(Test scene)을 실행하세요.");
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(StagePrefabPath);
        if (prefab == null) throw new System.Exception("Stage.prefab 없음: " + StagePrefabPath + " (StageAssetSetup.Build 먼저)");

        var log = new System.Text.StringBuilder();
        CombatStageEnvironment env = world.GetComponent<CombatStageEnvironment>();
        if (env == null) { env = Undo.AddComponent<CombatStageEnvironment>(world.gameObject); log.AppendLine("CombatStageEnvironment 추가"); }
        else log.AppendLine("기존 CombatStageEnvironment 재사용(삭제/재생성 없음)");

        Undo.RecordObject(env, "Link Stage Environment");
        env.world = world;
        env.worldCamera = world.worldCamera;
        env.worldRoot = world.worldRoot;
        env.stagePrefab = prefab;
        if (env.keyLight == null && world.worldRoot != null)
        {
            Transform k = world.worldRoot.Find(KeyLightName);
            if (k != null) { env.keyLight = k.GetComponent<Light>(); log.AppendLine("기존 " + KeyLightName + " 를 키 라이트로 연결"); }
            else log.AppendLine("키 라이트 없음 → 런타임에 'Stage Key Light' 생성");
        }
        EditorUtility.SetDirty(env);

        Undo.RecordObject(world, "Link Stage Environment");
        world.environment = env;
        EditorUtility.SetDirty(world);

        EditorSceneManager.MarkSceneDirty(world.gameObject.scene);
        log.Insert(0, "Stage Environment 설치(씬 저장 안 함). 지오메트리는 Play 진입 시 1회 생성.\n");
        log.AppendLine("PM 확인: 기존 2D StageFull/RingLayer/2D 무대 프레임은 RT가 불투명 3D로 바뀌면 가려지거나 이중으로 보입니다 → 통합 시 비활성 여부 결정.");
        return log.ToString();
    }

    [MenuItem("Tools/Combat3D/Stage Environment/Validate (Play only)")]
    public static void ValidateMenu() { Debug.Log(Validate()); }

    public static string Validate()
    {
        if (!Application.isPlaying) return "Play 중에만 검증합니다(미실행).";
        CombatStageEnvironment env = Object.FindAnyObjectByType<CombatStageEnvironment>(FindObjectsInactive.Include);
        if (env == null) return "CombatStageEnvironment 없음";
        if (!env.IsBuilt && !env.Build()) return "Build 실패(카메라/prefab 확인)";
        var sb = new System.Text.StringBuilder("=== StageEnvironment.Validate ===\n");
        sb.AppendLine(env.LastBuildReport ?? "(보고 없음)");
        sb.AppendLine("floorWorldY=" + env.FloorWorldY.ToString("0.000") + " (기대 worldRoot.y + groundY + floorSurfaceOffset)");
        sb.AppendLine("layer=" + env.stageLayer + " containerLayer=" + (env.Container != null ? env.Container.gameObject.layer : -1));
        float worst;
        sb.AppendLine(env.ValidateCoverage(out worst));
        sb.AppendLine(worst <= 0.001f ? "PASS(빈 픽셀 없음)" : "FAIL: 빈 픽셀 있음 → floor/wall/coverageMargin 조정");
        Light[] lights = Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        int onStage = 0;
        foreach (Light l in lights) if ((l.cullingMask & env.StageMask) != 0 && l.enabled) onStage++;
        sb.AppendLine("stageLayer를 비추는 활성 Light 수=" + onStage + " (PC_RPAsset PerObject 한도 4, key 1 + spot 풀 3)");
        return sb.ToString();
    }
}
