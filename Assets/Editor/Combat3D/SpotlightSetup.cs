using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// 대상 스포트라이트 설치(PM 실행). 활성 씬의 CombatPresentationDirector 오브젝트에 CombatSpotlightController를 붙이고 참조를 연결한다.
// 씬 저장은 하지 않는다(dirty 표시만). 다시 실행해도 컴포넌트를 중복으로 만들지 않는다. Light는 런타임 풀에서만 생성된다.
public static class SpotlightSetup
{
    public const string BeamShaderPath = "Assets/Scripts/Combat3D/Shaders/CombatSpotBeam.shader";

    // 빔 셰이더 정적 검사(씬 변경 없음): 에셋 존재·컴파일 오류·URP 지원.
    [MenuItem("Tools/Combat3D/Check Spotlight Beam Shader")]
    public static string CheckBeamShader()
    {
        Shader sh = AssetDatabase.LoadAssetAtPath<Shader>(BeamShaderPath);
        if (sh == null) return "FAIL: 빔 셰이더 에셋 없음 " + BeamShaderPath;
        if (ShaderUtil.ShaderHasError(sh)) return "FAIL: 빔 셰이더 컴파일 오류(Console 확인)";
        if (!sh.isSupported) return "FAIL: 빔 셰이더 현재 파이프라인 미지원";
        return "OK: " + sh.name + " passes " + sh.passCount;
    }

    [MenuItem("Tools/Combat3D/Install Target Spotlights")]
    public static string Install()
    {
        CombatPresentationDirector director = Object.FindAnyObjectByType<CombatPresentationDirector>(FindObjectsInactive.Include);
        if (director == null) return "FAIL: CombatPresentationDirector 없음(먼저 Install Presentation)";
        CombatSpotlightController spot = director.GetComponent<CombatSpotlightController>();
        if (spot == null) spot = Undo.AddComponent<CombatSpotlightController>(director.gameObject);
        spot.world = director.world;
        spot.battle = director.battle;
        spot.director = director;
        director.spotlights = spot;
        // 공기 중 빔 셰이더를 직렬화 참조로 연결(빌드 포함 보장). 이미 있으면 그대로.
        if (spot.beamShader == null) spot.beamShader = AssetDatabase.LoadAssetAtPath<Shader>(BeamShaderPath);
        EditorUtility.SetDirty(spot);
        EditorUtility.SetDirty(director);
        EditorSceneManager.MarkSceneDirty(director.gameObject.scene);
        string missing = (spot.world == null ? " world" : "") + (spot.battle == null ? " battle" : "") + (spot.beamShader == null ? " beamShader" : "");
        return (missing.Length == 0 ? "OK" : "WARN 참조 없음:" + missing) + " / " + director.TimingReport();
    }

    // Play 중 진단: 풀 크기·켜진 Light·큐·선택 키·마지막 시간 순서.
    public static string Status()
    {
        CombatSpotlightController spot = Object.FindAnyObjectByType<CombatSpotlightController>(FindObjectsInactive.Include);
        CombatPresentationDirector d = Object.FindAnyObjectByType<CombatPresentationDirector>(FindObjectsInactive.Include);
        if (spot == null) return "FAIL: 스포트라이트 없음";
        int lights = Object.FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length;
        return "pool " + spot.PoolSize + "/" + spot.maxLights + ", 켜짐 " + spot.ActiveLightCount + ", 큐 " + spot.ActiveCueCount +
            ", 빔 " + spot.ActiveBeamCount + "/" + spot.BeamCount + ", 빔공유리소스 " + spot.BeamResourceCount + (spot.BeamShaderMissing ? " (셰이더없음)" : "") +
            ", 빔Renderer 총 " + Object.FindObjectsByType<CombatSpotlightBeam>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length +
            ", 선택 " + spot.SelectedKey + ", 전환숨김 " + spot.TransitionHidden + ", 씬 Light 총 " + lights +
            "\n큐: " + spot.LastCueLog + (d != null ? "\n시간: " + d.LastTimeline + "\n전조 생략 누적 " + d.PrecastSkipCount + " / " + d.LastCueResult : "");
    }
}
