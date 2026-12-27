// Monster 3D asset builder + auditor (PairHand / SignHolder / Clown).
//
// 사용: Unity Editor(PM 단독)에서 MonsterAssetSetup.Build() 실행 -> Generated/Monsters 산출물 생성.
//       MonsterAssetSetup.Audit() -> 근거 JSON 반환 + Generated/Monsters/MonsterAudit.json 저장.
// 이 파일은 컴파일 검증/Editor 실행 전까지 "미실행" 상태이다. 리그/동작 정상 여부는 PM Play 검증 전 미확인.
//
// 정책
//  - 원본 FBX(Source)는 임포트 설정만 변경하며 파일 내용/Downloads 원본은 건드리지 않는다.
//  - 기본 모델과 동작 FBX의 뼈 계층/바인드포즈/샘플 bounds가 호환될 때만 기본 모델+클립 조합을 쓴다.
//    호환되지 않으면 "잘 맞는 animation FBX 자체"를 표시 모델로 쓴다.
//  - 표시 모델과 호환되지 않는 클립은 조용히 cross-rig 하지 않고 상태에서 제외 + 결과 JSON에 기록한다.
//  - Idle 은 제공 클립이 없으므로 임시 bind-pose(빈) 클립이다 (TEMP).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class MonsterAssetSetup
{
    // ---------- 테스트/제안값 (기획 아님) ----------
    public const float TargetHeightMeters = 2f;
    public const string SourceRoot = "Assets/Art/Combat3D/Source";
    public const string OutRoot = "Assets/Art/Combat3D/Generated/Monsters";
    const string AuditJsonPath = OutRoot + "/MonsterAudit.json";
    const float MaxBindposeDiffRelHeight = 0.05f; // 바인드포즈 차이 허용(모델 높이 대비)
    const float BoundsHeightMin = 0.4f, BoundsHeightMax = 2.5f; // 샘플 높이 / 기본 높이 허용 범위

    class MonsterDef
    {
        public string key;          // 내부 클립 접두
        public string prefab;       // 산출 prefab 이름
        public string basePrefix;   // tripo 기본 모델 파일명 접두
        public string attack, hit, attackHit; // 동작 FBX 파일명(확장자 제외)
        public string jpgName;      // 제공 텍스처 jpg 파일명(확장자 제외)
        // 원본 Take 프레임(30fps). Attack 0~24 / Hit 32~50은 ConfigureImporter 분리와 동일해야 한다(UpdateAnimations가 대조).
        public int attackFirst = 0, attackLast = 24, hitFirst = 32, hitLast = 50;
        public int contactFrame = 10, hitPeakFrame = 35;
        public string evidence = "원본 내장 제작 메모(공격 0~24 접촉~10, 휴지 24~32, 피격 32~50) + 2026-12-09 커브 대조. 접촉/정점 프레임은 1/30 샘플 확인 대기.";
    }

    static readonly MonsterDef[] Defs =
    {
        new MonsterDef { key="Jjakson",    prefab="PairHand",   basePrefix="tripo_convert_a766916b",
            attack="Spellbound_Jjakson_Attack",    hit="Spellbound_Jjakson_Hit",    attackHit="Spellbound_Jjakson_Attack_Hit",
            jpgName="tripo_rgb_122cca92-d68a-4d68-9375-a46f2a4b8975" },
        new MonsterDef { key="SignBearer", prefab="SignHolder", basePrefix="tripo_convert_bdc468d1",
            attack="Spellbound_SignBearer_Attack", hit="Spellbound_SignBearer_Hit", attackHit="Spellbound_SignBearer_Attack_Hit",
            jpgName="tripo_rgb_fe060485-7140-4ae0-80e4-15d4b960e04f", hitPeakFrame = 38 },
        new MonsterDef { key="Jester",     prefab="Clown",      basePrefix="tripo_convert_f1c91324",
            attack="Spellbound_Jester_Attack",     hit="Spellbound_Jester_Hit",     attackHit="Spellbound_Jester_Attack_Hit",
            jpgName="tripo_rgb_8731dfc4-0274-46c3-acca-9032c18c921b" },
    };

    // ---------- 결과/감사 데이터 ----------
    [Serializable] public class ClipInfo
    {
        public string name; public float length; public float frameRate; public bool loop;
        public int curveBindings; public int unresolvedBindings;
        public float rootDeltaX, rootDeltaY, rootDeltaZ; // 첫~끝 프레임 root 위치 변화(모델 로컬, 해당 FBX 자체 인스턴스)
        public string signature; // 샘플 포즈 요약(클립끼리 동일 여부 판단용)
    }
    [Serializable] public class BoundsInfo { public string label; public float t; public Vector3 min, max; }
    [Serializable] public class FileAudit
    {
        public string assetPath; public string role;
        public int meshCount, vertexCount, triangleCount, boneCount, transformCount, materialCount;
        public string animationType; public bool avatarValid; public bool avatarHuman;
        public Vector3 bindBoundsMin, bindBoundsMax; public float bindHeight;
        public string rootName;
        public List<ClipInfo> clips = new List<ClipInfo>();
        public List<string> notes = new List<string>();
    }
    [Serializable] public class CompatInfo
    {
        public string display, clipSource; public bool compatible; public string reason;
        public bool hierarchyEqual; public int onlyInDisplay, onlyInClipSource, unresolvedCurveBindings;
        public float bindposeMaxDiffMeters, bindposeMaxDiffRelHeight;
        public List<BoundsInfo> sampledBounds = new List<BoundsInfo>();
    }
    [Serializable] public class MonsterAudit
    {
        public string key, prefab, displayModel, displayChoice;
        public List<FileAudit> files = new List<FileAudit>();
        public List<CompatInfo> compat = new List<CompatInfo>();
        public List<string> verdictNotes = new List<string>();
    }
    [Serializable] public class AuditReport
    {
        public string generatedBy = "MonsterAssetSetup.Audit";
        public string status = "UNVERIFIED_UNTIL_PM_PLAY_CHECK";
        public string unityVersion;
        public List<MonsterAudit> monsters = new List<MonsterAudit>();
        public List<string> errors = new List<string>();
    }

    // =====================================================================
    // Public API
    // =====================================================================

    [MenuItem("Tools/Combat3D/Monsters/Build")]
    public static void BuildMenu() { Debug.Log(Build()); }

    [MenuItem("Tools/Combat3D/Monsters/Audit")]
    public static void AuditMenu() { Debug.Log(Audit()); }

    /// <summary>임포트 설정 -> 재질 -> 호환 판정 -> Animator -> prefab 생성. 요약 문자열 반환.</summary>
    public static string Build()
    {
        var log = new List<string>();
        try
        {
            EnsureFolder(OutRoot); EnsureFolder(OutRoot + "/Materials"); EnsureFolder(OutRoot + "/Animators");
            EnsureFolder(OutRoot + "/Clips");
            foreach (var d in Defs)
            {
                try { BuildOne(d, log); }
                catch (Exception e) { log.Add("[ERROR] " + d.prefab + ": " + e); Debug.LogException(e); }
            }
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            foreach (var d in Defs) { try { UpdateOne(d, log); } catch (Exception e) { log.Add("[ERROR] profile " + d.prefab + ": " + e); } }
            AssetDatabase.SaveAssets();
        }
        catch (Exception e) { log.Add("[ERROR] " + e); Debug.LogException(e); }
        log.Add("NOTE: prefab/Animator 생성만 완료. 실제 리그·동작 정상 여부는 PM Play 검증 전 '미확인'.");
        return string.Join("\n", log);
    }

    [MenuItem("Tools/Combat3D/Monsters/Update Animations (Profile only)")]
    public static void UpdateAnimationsMenu() { Debug.Log(UpdateAnimations()); }

    /// <summary>재빌드 없이 기존 prefab에 CombatMotionProfile만 추가/갱신. Importer/Controller/재질/정규화는 변경하지 않고 대조만 한다.
    /// Idle은 원본 휴지 포즈 정지 클립(BindPoseTEMP)이며 움직이는 Idle 추출이 아님을 profile에 기록.</summary>
    public static string UpdateAnimations()
    {
        var log = new List<string>();
        foreach (var d in Defs)
        {
            try { UpdateOne(d, log); }
            catch (Exception e) { log.Add("[ERROR] " + d.prefab + ": " + e); }
        }
        AssetDatabase.SaveAssets();
        return string.Join("\n", log);
    }

    static void UpdateOne(MonsterDef d, List<string> log)
    {
        string prefabPath = OutRoot + "/" + d.prefab + ".prefab";
        if (AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath) == null) { log.Add("[SKIP] prefab 없음 " + prefabPath); return; }
        var r = Resolve(d);
        // 분리 구간 대조(읽기 전용)
        bool rangesOk = true;
        foreach (var pair in new[] { new { path = r.attackPath, first = d.attackFirst, last = d.attackLast }, new { path = r.hitPath, first = d.hitFirst, last = d.hitLast } })
        {
            var imp = pair.path != null ? AssetImporter.GetAtPath(pair.path) as ModelImporter : null;
            var c = imp != null && imp.clipAnimations != null && imp.clipAnimations.Length > 0 ? imp.clipAnimations[0] : null;
            bool ok = c != null && Mathf.Approximately(c.firstFrame, pair.first) && Mathf.Approximately(c.lastFrame, pair.last);
            rangesOk &= ok;
            log.Add("  [Range] " + Path.GetFileName(pair.path ?? "(missing)") + " importer=" + (c == null ? "none" : c.firstFrame + "-" + c.lastFrame) + " expected=" + pair.first + "-" + pair.last + (ok ? " OK" : " MISMATCH"));
        }
        var attack = r.attackPath != null ? LoadClip(r.attackPath, d.key + "_Attack") : null;
        var hit = r.hitPath != null ? LoadClip(r.hitPath, d.key + "_Hit") : null;

        var root = PrefabUtility.LoadPrefabContents(prefabPath);
        try
        {
            var prof = root.GetComponent<CombatMotionProfile>();
            if (prof == null) prof = root.AddComponent<CombatMotionProfile>();
            const float fps = 30f;
            prof.sourceFbx = r.attackHitPath ?? r.attackPath ?? "";
            prof.sourceFps = fps;
            prof.attackSourceFrames = new Vector2Int(d.attackFirst, d.attackLast);
            prof.attackContactSourceFrame = d.contactFrame;
            prof.attackImpactSeconds = (d.contactFrame - d.attackFirst) / fps;
            prof.attackLaunchSeconds = 0f;
            prof.attackDurationSeconds = attack != null ? attack.length : (d.attackLast - d.attackFirst) / fps;
            prof.hitSourceFrames = new Vector2Int(d.hitFirst, d.hitLast);
            prof.hitDurationSeconds = hit != null ? hit.length : (d.hitLast - d.hitFirst) / fps;
            prof.hitPeakSeconds = (d.hitPeakFrame - d.hitFirst) / fps;
            prof.idleSourceFrames = new Vector2Int(-1, -1);
            prof.idleIsMovingSource = false; // 24~32 휴지 구간은 1° 미만: 움직이는 Idle 아님. Idle=Attack frame0 정지 포즈.
            prof.evidence = d.evidence + (rangesOk ? "" : " [WARN importer 구간 불일치]");
            PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            log.Add("[Profile] " + d.prefab + ": impact=" + prof.attackImpactSeconds.ToString("F3") + "s dur=" + prof.attackDurationSeconds.ToString("F3") +
                    "s hit=" + prof.hitDurationSeconds.ToString("F3") + "s hitPeak=" + prof.hitPeakSeconds.ToString("F3") + "s idle=원본 휴지 정지 포즈");
        }
        finally { PrefabUtility.UnloadPrefabContents(root); }
    }

    /// <summary>각 FBX 감사 + 호환 변형 sample bounds 근거 JSON 반환 및 저장.</summary>
    public static string Audit()
    {
        var report = new AuditReport { unityVersion = Application.unityVersion };
        foreach (var d in Defs)
        {
            try { report.monsters.Add(AuditOne(d)); }
            catch (Exception e) { report.errors.Add(d.prefab + ": " + e); }
        }
        string json = JsonUtility.ToJson(report, true);
        try
        {
            EnsureFolder(OutRoot);
            File.WriteAllText(ProjectPath(AuditJsonPath), json);
            AssetDatabase.ImportAsset(AuditJsonPath);
        }
        catch (Exception e) { report.errors.Add("save: " + e); json = JsonUtility.ToJson(report, true); }
        return json;
    }

    // =====================================================================
    // Build
    // =====================================================================

    class Resolved
    {
        public string basePath, attackPath, hitPath, attackHitPath, jpgPath;
    }

    static Resolved Resolve(MonsterDef d)
    {
        // AssetDatabase 기준 검색: 폴더명이 유니코드 NFD여도 경로 문자열 직접 조합하지 않는다.
        return new Resolved
        {
            basePath = FindModel(d.basePrefix, true),
            attackPath = FindModel(d.attack, false),
            hitPath = FindModel(d.hit, false),
            attackHitPath = FindModel(d.attackHit, false),
            jpgPath = FindAsset(d.jpgName, "t:Texture2D"),
        };
    }

    static string FindModel(string name, bool prefix)
    {
        var guids = AssetDatabase.FindAssets(name + " t:Model", new[] { SourceRoot });
        foreach (var g in guids)
        {
            string p = AssetDatabase.GUIDToAssetPath(g);
            string n = Path.GetFileNameWithoutExtension(p);
            if (prefix ? n.StartsWith(name, StringComparison.Ordinal) : n == name) return p;
        }
        return null;
    }

    static string FindAsset(string name, string filter)
    {
        foreach (var g in AssetDatabase.FindAssets(name + " " + filter, new[] { SourceRoot }))
        {
            string p = AssetDatabase.GUIDToAssetPath(g);
            if (Path.GetFileNameWithoutExtension(p) == name) return p;
        }
        return null;
    }

    static void BuildOne(MonsterDef d, List<string> log)
    {
        var r = Resolve(d);
        log.Add("== " + d.prefab + " (" + d.key + ")");
        if (r.basePath == null) log.Add("  [MISSING] base model " + d.basePrefix);
        if (r.attackPath == null) log.Add("  [MISSING] " + d.attack);
        if (r.hitPath == null) log.Add("  [MISSING] " + d.hit);
        if (r.attackHitPath == null) log.Add("  [MISSING] " + d.attackHit);
        if (r.jpgPath == null) log.Add("  [MISSING] texture " + d.jpgName);
        if (r.attackPath == null && r.basePath == null) return;

        // 1) import settings
        ConfigureImporter(r.basePath, null, d, log);
        ConfigureImporter(r.attackPath, d.key + "_Attack", d, log);
        ConfigureImporter(r.hitPath, d.key + "_Hit", d, log);
        ConfigureImporter(r.attackHitPath, d.key + "_AttackHit", d, log);

        // 2) display model choice by compatibility
        var sources = new[] { r.attackPath, r.hitPath, r.attackHitPath };
        string display = null; string choice = null;
        var candidates = new List<string>();
        if (r.basePath != null) candidates.Add(r.basePath);
        if (r.attackPath != null) candidates.Add(r.attackPath);
        int bestScore = -1; string bestPath = null; string bestWhy = null;
        foreach (var cand in candidates)
        {
            int score = 0; bool core = true;
            for (int i = 0; i < sources.Length; i++)
            {
                if (sources[i] == null) { if (i < 2) core = false; continue; }
                var c = EvaluateCompat(cand, sources[i]);
                log.Add("  compat display=" + Path.GetFileName(cand) + " clip=" + Path.GetFileName(sources[i]) +
                        " -> " + (c.compatible ? "OK" : "INCOMPAT") + " (" + c.reason + ")");
                if (c.compatible) score += (i < 2) ? 10 : 1; else if (i < 2) core = false;
            }
            if (core) { display = cand; choice = cand == r.basePath ? "baseModel" : "attackFbxAsDisplay"; break; }
            if (score > bestScore) { bestScore = score; bestPath = cand; bestWhy = "partial"; }
        }
        if (display == null)
        {
            display = bestPath; choice = (bestPath == r.basePath ? "baseModel" : "attackFbxAsDisplay") + "(PARTIAL)";
            log.Add("  [WARN] 필수(Attack/Hit) 호환 표시 모델 없음 -> " + choice + ". 비호환 클립은 상태에서 제외 (cross-rig 강요 안함).");
        }
        if (display == null) { log.Add("  [FAIL] 표시 모델 없음"); return; }
        log.Add("  display model: " + display + " [" + choice + "]");

        // 3) clips usable with this display model
        var clipAttack = CompatClip(display, r.attackPath, d.key + "_Attack", log);
        var clipHit = CompatClip(display, r.hitPath, d.key + "_Hit", log);
        var clipAH = CompatClip(display, r.attackHitPath, d.key + "_AttackHit", log);
        var poseClip = clipAttack ?? clipHit ?? clipAH;
        var idle = CreateIdleClip(d.key, poseClip, log);

        // 4) material
        var mat = CreateMaterial(d, r.jpgPath, log);

        // 5) controller
        var controller = CreateController(d, idle, clipAttack, clipHit, clipAH, log);

        // 6) prefab
        BuildPrefab(d, display, mat, controller, poseClip, new[] { clipAttack, clipHit, clipAH }, log);
    }

    static void ConfigureImporter(string path, string clipName, MonsterDef d, List<string> log)
    {
        if (path == null) return;
        var imp = AssetImporter.GetAtPath(path) as ModelImporter;
        if (imp == null) { log.Add("  [WARN] not ModelImporter: " + path); return; }
        bool changed = false;
        if (imp.animationType != ModelImporterAnimationType.Generic) { imp.animationType = ModelImporterAnimationType.Generic; changed = true; }
        if (imp.avatarSetup != ModelImporterAvatarSetup.CreateFromThisModel) { imp.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel; changed = true; }
        if (imp.materialImportMode != ModelImporterMaterialImportMode.None) { imp.materialImportMode = ModelImporterMaterialImportMode.None; changed = true; }
        if (imp.optimizeGameObjects) { imp.optimizeGameObjects = false; changed = true; } // 뼈 계층 유지
        if (imp.importCameras) { imp.importCameras = false; changed = true; }
        if (imp.importLights) { imp.importLights = false; changed = true; }
        if (clipName != null)
        {
            imp.importAnimation = true;
            var defaults = imp.defaultClipAnimations;
            var want = new List<ModelImporterClipAnimation>();
            if (defaults != null && defaults.Length > 0)
            {
                // 제공 FBX 내부 제작자 메모: 공격 0~24f, 피격 32~50f (30fps).
                // 세 FBX는 같은 전체 테이크이므로 상태별 구간을 분리한다. AttackHit에는 전체를 보존.
                var c = defaults[0];
                c.name = clipName; c.loopTime = false; c.loopPose = false;
                if (clipName.EndsWith("_Attack", StringComparison.Ordinal))
                {
                    c.firstFrame = 0f;
                    c.lastFrame = 24f;
                }
                else if (clipName.EndsWith("_Hit", StringComparison.Ordinal))
                {
                    c.firstFrame = 32f;
                    c.lastFrame = 50f;
                }
                c.lockRootRotation = true; c.lockRootHeightY = true; c.lockRootPositionXZ = true;
                c.keepOriginalOrientation = true; c.keepOriginalPositionY = true; c.keepOriginalPositionXZ = true;
                want.Add(c);
            }
            if (!ClipsEqual(imp.clipAnimations, want)) { imp.clipAnimations = want.ToArray(); changed = true; }
        }
        else if (imp.importAnimation) { imp.importAnimation = false; changed = true; } // 기본 모델은 애니메이션 없음
        if (changed) { imp.SaveAndReimport(); log.Add("  importer updated: " + path); }
    }

    static bool ClipsEqual(ModelImporterClipAnimation[] a, List<ModelImporterClipAnimation> b)
    {
        if (a == null || a.Length != b.Count) return false;
        for (int i = 0; i < a.Length; i++)
            if (a[i].name != b[i].name || a[i].firstFrame != b[i].firstFrame || a[i].lastFrame != b[i].lastFrame ||
                a[i].loopTime != b[i].loopTime || a[i].lockRootPositionXZ != b[i].lockRootPositionXZ) return false;
        return true;
    }

    static AnimationClip CompatClip(string display, string clipSource, string clipName, List<string> log)
    {
        if (clipSource == null) return null;
        var c = EvaluateCompat(display, clipSource);
        if (!c.compatible)
        {
            log.Add("  [EXCLUDED] " + clipName + " : 표시 모델과 비호환 -> 상태 미생성 (" + c.reason + ")");
            return null;
        }
        var clip = LoadClip(clipSource, clipName);
        if (clip == null) log.Add("  [WARN] clip not found in " + clipSource + " (" + clipName + ")");
        else log.Add("  clip " + clip.name + " len=" + clip.length.ToString("F4") + "s fps=" + clip.frameRate);
        return clip;
    }

    static AnimationClip LoadClip(string path, string preferredName)
    {
        var clips = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
            .Where(c => !c.name.StartsWith("__preview__")).ToList();
        return clips.FirstOrDefault(c => c.name == preferredName) ?? clips.FirstOrDefault();
    }

    static AnimationClip CreateIdleClip(string key, AnimationClip poseSource, List<string> log)
    {
        // TEMP: 제공 Idle 없음. poseSource(Attack 우선) 의 frame 0 값을 모든 binding 에 상수 curve 로 고정한 정지 포즈.
        // 빈 clip(bind pose)은 애니메이션 포즈와 스케일/뼈 포즈가 달라 크기가 어긋나므로 쓰지 않는다.
        string p = OutRoot + "/Clips/" + key + "_Idle_BindPoseTEMP.anim";
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(p);
        bool create = clip == null;
        if (create) clip = new AnimationClip { name = key + "_Idle_BindPoseTEMP", frameRate = 30f };
        else clip.ClearCurves(); // GUID를 유지해 재빌드 시 컨트롤러 참조가 끊어지지 않게 한다.
        if (poseSource != null)
        {
            int n = 0;
            foreach (var b in AnimationUtility.GetCurveBindings(poseSource))
            {
                var c = AnimationUtility.GetEditorCurve(poseSource, b);
                if (c == null || c.length == 0) continue;
                float v = c.Evaluate(0f);
                AnimationUtility.SetEditorCurve(clip, b, new AnimationCurve(new Keyframe(0f, v), new Keyframe(1f, v)));
                n++;
            }
            log.Add("  idle(TEMP) = frame0 hold of " + poseSource.name + " (" + n + " curves)");
        }
        else log.Add("  [WARN] idle pose source 없음 -> 빈 clip (bind pose, 크기 불일치 가능)");
        if (create) AssetDatabase.CreateAsset(clip, p);
        else EditorUtility.SetDirty(clip);
        var s = AnimationUtility.GetAnimationClipSettings(clip);
        s.loopTime = true; AnimationUtility.SetAnimationClipSettings(clip, s);
        EditorUtility.SetDirty(clip);
        return clip;
    }

    static Material CreateMaterial(MonsterDef d, string jpgPath, List<string> log)
    {
        string p = OutRoot + "/Materials/" + d.prefab + "_Mat.mat";
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) { log.Add("  [WARN] URP/Lit shader not found"); shader = Shader.Find("Standard"); }
        var m = AssetDatabase.LoadAssetAtPath<Material>(p);
        if (m == null) { m = new Material(shader) { name = d.prefab + "_Mat" }; AssetDatabase.CreateAsset(m, p); }
        else m.shader = shader;
        var tex = jpgPath != null ? AssetDatabase.LoadAssetAtPath<Texture2D>(jpgPath) : null;
        if (tex == null) log.Add("  [WARN] texture missing -> material has no BaseMap");
        if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex);
        if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", Color.white);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.25f); // 테스트값
        EditorUtility.SetDirty(m);
        return m;
    }

    static AnimatorController CreateController(MonsterDef d, AnimationClip idle, AnimationClip atk, AnimationClip hit,
        AnimationClip atkHit, List<string> log)
    {
        string p = OutRoot + "/Animators/" + d.prefab + ".controller";
        var ctl = AssetDatabase.LoadAssetAtPath<AnimatorController>(p);
        if (ctl == null) ctl = AnimatorController.CreateAnimatorControllerAtPath(p);
        else
        {
            // 컨트롤러 에셋을 삭제하면 열린 씬/프리팹의 캐시 참조가 null이 된다.
            // 같은 에셋 안의 그래프만 갱신하고 GUID와 참조를 보존한다.
            var graph = ctl.layers[0].stateMachine;
            foreach (var transition in graph.anyStateTransitions) graph.RemoveAnyStateTransition(transition);
            foreach (var state in graph.states) graph.RemoveState(state.state);
            ctl.parameters = Array.Empty<AnimatorControllerParameter>();
        }
        ctl.AddParameter("Attack", AnimatorControllerParameterType.Trigger);
        ctl.AddParameter("Hit", AnimatorControllerParameterType.Trigger);
        ctl.AddParameter("AttackHit", AnimatorControllerParameterType.Trigger);
        var sm = ctl.layers[0].stateMachine;
        var sIdle = sm.AddState("Idle"); sIdle.motion = idle; sm.defaultState = sIdle;

        // Idle -> Attack. 피격이 공격 도중 들어오면 Any State->Hit 로 끊고 Hit 후 Idle 복귀(정책).
        if (atk != null)
        {
            var s = sm.AddState("Attack"); s.motion = atk;
            var t = sIdle.AddTransition(s); t.hasExitTime = false; t.duration = 0.05f; t.AddCondition(AnimatorConditionMode.If, 0, "Attack");
            var back = s.AddTransition(sIdle); back.hasExitTime = true; back.exitTime = 1f; back.duration = 0.1f;
        }
        else log.Add("  [NO STATE] Attack (비호환/누락)");
        if (hit != null)
        {
            var s = sm.AddState("Hit"); s.motion = hit;
            var t = sm.AddAnyStateTransition(s); t.hasExitTime = false; t.duration = 0.03f; t.canTransitionToSelf = true;
            t.AddCondition(AnimatorConditionMode.If, 0, "Hit");
            var back = s.AddTransition(sIdle); back.hasExitTime = true; back.exitTime = 1f; back.duration = 0.1f;
        }
        else log.Add("  [NO STATE] Hit (비호환/누락)");
        if (atkHit != null)
        {
            // Attack_Hit 파일의 정확한 용도는 미확정. 별도 상태/트리거로만 노출하고 기획 행동에 임의 매핑하지 않는다.
            var s = sm.AddState("AttackHit"); s.motion = atkHit;
            var t = sIdle.AddTransition(s); t.hasExitTime = false; t.duration = 0.05f; t.AddCondition(AnimatorConditionMode.If, 0, "AttackHit");
            var back = s.AddTransition(sIdle); back.hasExitTime = true; back.exitTime = 1f; back.duration = 0.1f;
        }
        EditorUtility.SetDirty(ctl);
        return ctl;
    }

    static void BuildPrefab(MonsterDef d, string displayPath, Material mat, AnimatorController ctl,
        AnimationClip poseClip, AnimationClip[] allClips, List<string> log)
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(displayPath);
        var scene = EditorSceneManager.NewPreviewScene();
        try
        {
            // --- 측정: 별도 인스턴스에서 실제 clip 포즈를 샘플한 뒤 월드 Bake bounds 로 정규화 ---
            var mi = (GameObject)PrefabUtility.InstantiatePrefab(model, scene);
            mi.transform.localPosition = Vector3.zero; mi.transform.localRotation = Quaternion.identity; mi.transform.localScale = Vector3.one;
            var bind = BakedBounds(mi, true);
            Bounds pose;
            if (poseClip != null) { poseClip.SampleAnimation(mi, 0f); pose = BakedBounds(mi, true); }
            else pose = bind;
            float h = Mathf.Max(0.0001f, pose.size.y);
            float s = TargetHeightMeters / h;
            log.Add("  measure bind size=" + bind.size.ToString("F3") + " | frame0 pose size=" + pose.size.ToString("F3") +
                    " center=" + pose.center.ToString("F3") + " -> scale " + s.ToString("F4") + " (height " + TargetHeightMeters + "m)");
            if (bind.size.y > 0f && Mathf.Abs(pose.size.y / bind.size.y - 1f) > 0.25f)
                log.Add("  [NOTE] bind 와 clip frame0 높이가 " + (pose.size.y / bind.size.y).ToString("F2") + "배 다름 -> clip 포즈 기준으로 정규화(bind 기준 아님)");
            // 다른 clip 들이 정규화 범위(2m) 안에 있는지 기록 (수정 안 함)
            foreach (var c in allClips)
            {
                if (c == null) continue;
                foreach (float f in new[] { 0f, 0.5f, 1f })
                {
                    c.SampleAnimation(mi, c.length * f); var bb = BakedBounds(mi, true);
                    log.Add("    check " + c.name + " t=" + (c.length * f).ToString("F2") + " height=" + (bb.size.y * s).ToString("F2") +
                            "m minY=" + ((bb.min.y - pose.min.y) * s).ToString("F2") + "m");
                }
            }
            UnityEngine.Object.DestroyImmediate(mi);

            // --- 구성: root(바닥0) / Visual(스케일·오프셋) / Model(Animator, 항등) ---
            // 스케일·오프셋을 Animator 가 덮어쓰지 않도록 Model 이 아닌 Visual 에 둔다.
            var root = new GameObject(d.prefab);
            SceneManager.MoveGameObjectToScene(root, scene);
            var visual = new GameObject("Visual");
            visual.transform.SetParent(root.transform, false);
            visual.transform.localScale = Vector3.one * s;
            visual.transform.localPosition = new Vector3(-pose.center.x * s, -pose.min.y * s, -pose.center.z * s);
            var inst = (GameObject)PrefabUtility.InstantiatePrefab(model, scene);
            inst.name = "Model";
            inst.transform.SetParent(visual.transform, false);
            inst.transform.localPosition = Vector3.zero; inst.transform.localRotation = Quaternion.identity; inst.transform.localScale = Vector3.one;

            foreach (var smr in inst.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mats = new Material[Mathf.Max(1, smr.sharedMaterials.Length)];
                for (int i = 0; i < mats.Length; i++) mats[i] = mat;
                smr.sharedMaterials = mats;
                smr.updateWhenOffscreen = true; // 클립 중 culling 방지
            }
            foreach (var mr in inst.GetComponentsInChildren<MeshRenderer>(true))
            {
                var mats = new Material[Mathf.Max(1, mr.sharedMaterials.Length)];
                for (int i = 0; i < mats.Length; i++) mats[i] = mat;
                mr.sharedMaterials = mats;
            }

            var anim = inst.GetComponent<Animator>();
            if (anim == null) anim = inst.AddComponent<Animator>();
            anim.runtimeAnimatorController = ctl;
            anim.applyRootMotion = false;
            anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            string path = OutRoot + "/" + d.prefab + ".prefab";
            var saved = PrefabUtility.SaveAsPrefabAsset(root, path);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            log.Add(saved != null ? "  saved " + path : "  [FAIL] prefab save " + path);
        }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
    }

    // =====================================================================
    // Compatibility
    // =====================================================================

    static CompatInfo EvaluateCompat(string displayPath, string clipSourcePath)
    {
        var info = new CompatInfo { display = displayPath, clipSource = clipSourcePath };
        if (displayPath == clipSourcePath)
        {
            info.compatible = true; info.hierarchyEqual = true; info.reason = "self";
            return info;
        }
        var scene = EditorSceneManager.NewPreviewScene();
        try
        {
            var dm = AssetDatabase.LoadAssetAtPath<GameObject>(displayPath);
            var cm = AssetDatabase.LoadAssetAtPath<GameObject>(clipSourcePath);
            if (dm == null || cm == null) { info.reason = "model load failed"; return info; }
            var di = (GameObject)PrefabUtility.InstantiatePrefab(dm, scene);
            var ci = (GameObject)PrefabUtility.InstantiatePrefab(cm, scene);
            try
            {
                var dp = new HashSet<string>(RelPaths(di)); var cp = new HashSet<string>(RelPaths(ci));
                info.onlyInDisplay = dp.Count(x => !cp.Contains(x)); info.onlyInClipSource = cp.Count(x => !dp.Contains(x));
                info.hierarchyEqual = info.onlyInDisplay == 0 && info.onlyInClipSource == 0;

                var bd = BakedBounds(di); float height = Mathf.Max(0.0001f, bd.size.y);
                info.bindposeMaxDiffMeters = BindposeMaxDiff(di, ci);
                info.bindposeMaxDiffRelHeight = info.bindposeMaxDiffMeters / height;

                var clip = LoadClip(clipSourcePath, null);
                if (clip == null) { info.reason = "no clip"; return info; }
                info.unresolvedCurveBindings = CountUnresolved(clip, di);

                bool boundsOk = true; string badWhy = "";
                foreach (float f in new[] { 0f, 0.5f, 1f })
                {
                    float t = clip.length * f;
                    clip.SampleAnimation(di, t);
                    var bb = BakedBounds(di);
                    info.sampledBounds.Add(new BoundsInfo { label = "display+clip", t = t, min = bb.min, max = bb.max });
                    float ratio = bb.size.y / height;
                    if (float.IsNaN(bb.size.y) || float.IsInfinity(bb.size.y) || ratio < BoundsHeightMin || ratio > BoundsHeightMax)
                    { boundsOk = false; badWhy = "sample height ratio " + ratio.ToString("F2") + " @t=" + t.ToString("F2"); }
                }
                bool ok = info.unresolvedCurveBindings == 0 && info.bindposeMaxDiffRelHeight <= MaxBindposeDiffRelHeight && boundsOk;
                info.compatible = ok;
                info.reason = ok ? "curves resolved, bindpose diff " + info.bindposeMaxDiffRelHeight.ToString("P1") + ", bounds sane"
                    : (info.unresolvedCurveBindings > 0 ? "unresolved curve bindings " + info.unresolvedCurveBindings + "; " : "") +
                      (info.bindposeMaxDiffRelHeight > MaxBindposeDiffRelHeight ? "bindpose diff " + info.bindposeMaxDiffRelHeight.ToString("P1") + "; " : "") +
                      (boundsOk ? "" : badWhy);
            }
            finally { }
        }
        catch (Exception e) { info.compatible = false; info.reason = "exception: " + e.Message; }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
        return info;
    }

    static IEnumerable<string> RelPaths(GameObject root)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t == root.transform) continue;
            yield return AnimationUtility.CalculateTransformPath(t, root.transform);
        }
    }

    static int CountUnresolved(AnimationClip clip, GameObject inst)
    {
        int bad = 0;
        foreach (var b in AnimationUtility.GetCurveBindings(clip))
        {
            if (string.IsNullOrEmpty(b.path)) continue;
            if (inst.transform.Find(b.path) == null) bad++;
        }
        return bad;
    }

    static float BindposeMaxDiff(GameObject a, GameObject b)
    {
        var map = new Dictionary<string, Vector3>();
        foreach (var smr in a.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr.sharedMesh == null) continue;
            var bp = smr.sharedMesh.bindposes; var bones = smr.bones;
            for (int i = 0; i < bones.Length && i < bp.Length; i++)
                if (bones[i] != null) map[bones[i].name] = bp[i].inverse.GetColumn(3);
        }
        float max = 0f; int matched = 0;
        foreach (var smr in b.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr.sharedMesh == null) continue;
            var bp = smr.sharedMesh.bindposes; var bones = smr.bones;
            for (int i = 0; i < bones.Length && i < bp.Length; i++)
            {
                if (bones[i] == null) continue;
                Vector3 pa;
                if (!map.TryGetValue(bones[i].name, out pa)) continue;
                Vector3 pb = bp[i].inverse.GetColumn(3);
                max = Mathf.Max(max, Vector3.Distance(pa, pb)); matched++;
            }
        }
        return matched == 0 ? float.PositiveInfinity : max;
    }

    /// <summary>모든 renderer의 현재 포즈 bounds (root 로컬 공간 기준, SkinnedMesh 는 BakeMesh).</summary>
    static Bounds BakedBounds(GameObject root) { return BakedBounds(root, false); }

    /// <param name="inParentSpace">false: root 로컬(root 자신의 localScale 제외 — compat/audit 근거용 기존 동작).
    /// true: root 의 부모 공간(부모가 월드 항등이면 월드) — clip 이 root localScale 을 바꾸는 것까지 포함한 physical bounds. 정규화 전용.</param>
    static Bounds BakedBounds(GameObject root, bool inParentSpace)
    {
        bool has = false; Bounds total = new Bounds();
        Matrix4x4 w2r = inParentSpace
            ? (root.transform.parent != null ? root.transform.parent.worldToLocalMatrix : Matrix4x4.identity)
            : root.transform.worldToLocalMatrix;
        var tmp = new Mesh();
        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
        {
            Bounds b; Matrix4x4 l2r;
            var smr = r as SkinnedMeshRenderer;
            if (smr != null && smr.sharedMesh != null)
            {
                smr.BakeMesh(tmp, false); b = tmp.bounds;
                // PM 실측: BakeMesh(false) 결과는 이미 월드 스케일이 반영된 좌표(smr.lossyScale 포함)다.
                // 따라서 position/rotation 만 쓰고 스케일은 곱하지 않는다(중복 스케일 -> 과소 측정 버그였음).
                l2r = w2r * Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
            }
            else if (r is MeshRenderer)
            {
                var mf = r.GetComponent<MeshFilter>(); if (mf == null || mf.sharedMesh == null) continue;
                b = mf.sharedMesh.bounds; l2r = w2r * r.transform.localToWorldMatrix;
            }
            else continue;
            var c = b.center; var e = b.extents;
            for (int i = 0; i < 8; i++)
            {
                var corner = c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z);
                var p = l2r.MultiplyPoint3x4(corner);
                if (!has) { total = new Bounds(p, Vector3.zero); has = true; } else total.Encapsulate(p);
            }
        }
        UnityEngine.Object.DestroyImmediate(tmp);
        return has ? total : new Bounds(Vector3.zero, Vector3.zero);
    }

    // =====================================================================
    // Audit
    // =====================================================================

    static MonsterAudit AuditOne(MonsterDef d)
    {
        var r = Resolve(d);
        var a = new MonsterAudit { key = d.key, prefab = d.prefab };
        var all = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string,string>("base", r.basePath), new KeyValuePair<string,string>("attack", r.attackPath),
            new KeyValuePair<string,string>("hit", r.hitPath), new KeyValuePair<string,string>("attackHit", r.attackHitPath),
        };
        foreach (var kv in all)
        {
            if (kv.Value == null) { a.verdictNotes.Add("MISSING file role=" + kv.Key); continue; }
            a.files.Add(AuditFile(kv.Key, kv.Value));
        }
        // 호환 행렬: base<->각 동작, 그리고 attack FBX 기준 hit/attackHit
        var pairs = new List<KeyValuePair<string, string>>();
        foreach (var src in new[] { r.attackPath, r.hitPath, r.attackHitPath })
        {
            if (src == null) continue;
            if (r.basePath != null) pairs.Add(new KeyValuePair<string, string>(r.basePath, src));
            if (r.attackPath != null && src != r.attackPath) pairs.Add(new KeyValuePair<string, string>(r.attackPath, src));
        }
        foreach (var p in pairs) a.compat.Add(EvaluateCompat(p.Key, p.Value));

        // 현재 Build가 고를 표시 모델(읽기 전용 판정)
        string choice = null;
        foreach (var cand in new[] { r.basePath, r.attackPath })
        {
            if (cand == null) continue;
            bool ok = true;
            foreach (var src in new[] { r.attackPath, r.hitPath })
            {
                if (src == null) { ok = false; continue; }
                var c = a.compat.FirstOrDefault(x => x.display == cand && x.clipSource == src) ?? EvaluateCompat(cand, src);
                if (!c.compatible) ok = false;
            }
            if (ok) { choice = cand; break; }
        }
        a.displayModel = choice; a.displayChoice = choice == null ? "NONE_FULLY_COMPATIBLE" : (choice == r.basePath ? "baseModel" : "attackFbxAsDisplay");
        a.verdictNotes.Add("Jjakson_Attack expected length 1.6667s (PM import 확인용)");
        a.verdictNotes.Add("리그 정상/동작 품질은 PM Play 검증 전 미확인");
        return a;
    }

    static FileAudit AuditFile(string role, string path)
    {
        var f = new FileAudit { assetPath = path, role = role };
        var imp = AssetImporter.GetAtPath(path) as ModelImporter;
        if (imp != null)
        {
            f.animationType = imp.animationType.ToString();
            var av = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Avatar>().FirstOrDefault();
            f.avatarValid = av != null && av.isValid; f.avatarHuman = av != null && av.isHuman;
        }
        var scene = EditorSceneManager.NewPreviewScene();
        try
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var inst = (GameObject)PrefabUtility.InstantiatePrefab(model, scene);
            f.rootName = inst.name;
            var smrs = inst.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var mfs = inst.GetComponentsInChildren<MeshFilter>(true);
            var meshes = new HashSet<Mesh>();
            foreach (var s in smrs) if (s.sharedMesh != null) meshes.Add(s.sharedMesh);
            foreach (var m in mfs) if (m.sharedMesh != null) meshes.Add(m.sharedMesh);
            f.meshCount = meshes.Count;
            foreach (var m in meshes)
            {
                f.vertexCount += m.vertexCount;
                for (int i = 0; i < m.subMeshCount; i++) f.triangleCount += (int)(m.GetIndexCount(i) / 3);
            }
            var bones = new HashSet<Transform>();
            foreach (var s in smrs) foreach (var b in s.bones) if (b != null) bones.Add(b);
            f.boneCount = bones.Count;
            f.transformCount = inst.GetComponentsInChildren<Transform>(true).Length;
            var mats = new HashSet<Material>();
            foreach (var r in inst.GetComponentsInChildren<Renderer>(true)) foreach (var m in r.sharedMaterials) if (m != null) mats.Add(m);
            f.materialCount = mats.Count;
            var bb = BakedBounds(inst); f.bindBoundsMin = bb.min; f.bindBoundsMax = bb.max; f.bindHeight = bb.size.y;

            foreach (var clip in AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__")))
            {
                var ci = new ClipInfo { name = clip.name, length = clip.length, frameRate = clip.frameRate, loop = clip.isLooping };
                var bindings = AnimationUtility.GetCurveBindings(clip);
                ci.curveBindings = bindings.Length; ci.unresolvedBindings = CountUnresolved(clip, inst);
                Transform rootBone = FindRootBone(inst, smrs);
                clip.SampleAnimation(inst, 0f); Vector3 p0 = rootBone != null ? rootBone.localPosition : Vector3.zero; var b0 = BakedBounds(inst);
                float mid = clip.length * 0.5f; clip.SampleAnimation(inst, mid); var bm = BakedBounds(inst);
                clip.SampleAnimation(inst, clip.length); Vector3 p1 = rootBone != null ? rootBone.localPosition : Vector3.zero; var b1 = BakedBounds(inst);
                var dlt = p1 - p0; ci.rootDeltaX = dlt.x; ci.rootDeltaY = dlt.y; ci.rootDeltaZ = dlt.z;
                ci.signature = string.Format("b0:{0:F3},{1:F3}|bm:{2:F3},{3:F3}|b1:{4:F3},{5:F3}",
                    b0.min.y, b0.max.y, bm.min.y + bm.center.x, bm.max.y + bm.center.z, b1.min.y, b1.max.y);
                f.clips.Add(ci);
            }
            if (f.clips.Count == 0) f.notes.Add("no clips");
        }
        catch (Exception e) { f.notes.Add("exception: " + e.Message); }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
        return f;
    }

    static Transform FindRootBone(GameObject inst, SkinnedMeshRenderer[] smrs)
    {
        foreach (var s in smrs) if (s.rootBone != null) return s.rootBone;
        return inst.transform.childCount > 0 ? inst.transform.GetChild(0) : null;
    }

    // =====================================================================
    // util
    // =====================================================================

    static void EnsureFolder(string assetPath)
    {
        if (AssetDatabase.IsValidFolder(assetPath)) return;
        string parent = Path.GetDirectoryName(assetPath).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(assetPath));
    }

    static string ProjectPath(string assetPath)
    {
        return Path.GetFullPath(Path.Combine(Application.dataPath, "..", assetPath));
    }
}
