// 플레이어 3종(Warrior/Archor/Magicion) 3D 자산 Builder + Audit.
// 실행은 PM이 한다 (Unity Editor 메뉴 또는 MCP execute). 이 파일은 prefab/meta를 손편집하지 않고 API로만 생성한다.
// Build(): 원본 FBX 임포트 설정(Generic, root motion 고정) + URP/Lit 재질 + Animator + Prefab 3종.
// Audit(): FBX 별 계측 결과를 JSON 문자열로 반환/저장. "사용 가능" 판정은 PM의 실재생 후.
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Combat3D.EditorTools
{
    public static class PlayerAssetSetup
    {
        // ───────── 튜닝/미확인 값 (필드화) ─────────
        public static float TargetHeight = 2f;              // prefab 높이(m) 정규화 목표
        public static float DefaultSmoothness = 0.2f;       // 원본 Roughness 맵 없음: 임시값
        public static float HitFallbackDuration = 0.3f;     // Hit 임시 클립 길이(초)
        public static string[] WeaponKeywords = { "sword", "staff", "bow", "arrow", "weapon", "string" };

        public const string SourceRoot = "Assets/Art/Combat3D/Source/캐릭터/플레이어블";
        public const string OutRoot = "Assets/Art/Combat3D/Generated/Players";

        class Spec
        {
            public string prefabName, fbx, bodyTex, weaponTex;
            // 미확인: 원본 모델의 정면. 목표는 공통 +X. 현재 가정=원본이 +Z를 본다 → yaw +90. PM이 실재생 후 확정.
            public float yawToPlusX = 90f;
            public bool yawConfirmed = false;
            // 원본 Take 프레임 구간(끝 포함, 30fps). null=미확정 → 기존 동작(전체 Take/정지 fallback) 유지.
            public int[] idleFrames, attackFrames, hitFrames;
            public int contactFrame = -1, launchFrame = -1;
            public string evidence = "";
            public bool confirmed;                 // false면 UpdateAnimations가 적용하지 않음(force=true일 때만)
            public string projectileRenderer = ""; // 원본 비행 발사체 렌더러 이름(Profile.sourceProjectileRenderer)
        }

        static readonly Spec[] Specs =
        {
            // 2026-12-09 근거: Audit20261209 raw 샘플 + sheet_Warrior_raw(.25s) + sheet_Warrior_raw_5.2-6(1/30) + probe(손-검 거리 0.209 고정).
            //  Idle f0~59: f57~63 속도0, f59 시작 대비 최대 0.46° (호흡 1주기). Attack f116~202: f116 시작 대비 0.34°(Idle에서 튐 없이 진입),
            //  들기 f120~159, 내려베기 f160~167(최고속 f164~166), 접촉 f166, 유지 f168~182, 복귀 ~f202(0.42°). Hit 미확정(f230~279 측면 확인 필요).
            //  사전준비 단축안: attack 시작 f126은 Idle 대비 17° 차이 → 크로스페이드 0.15s 이상 필요. PM/visual 확인 후 결정.
            new Spec { prefabName = "Warrior", fbx = "warrior/Warrior.fbx",  bodyTex = "warrior/T_Warrior.png",   weaponTex = "warrior/T_Sword.jpg",
                       // PM 결정(2026-12-09): Attack f135~201(준비가 읽히는 지점~회수), Idle f0~60. f135는 Idle 대비 약41° → Actor 크로스페이드로 진입.
                       idleFrames = new[] { 0, 60 }, attackFrames = new[] { 135, 201 }, contactFrame = 167, // PM 실측: 검 MeshFilter 전 vertex world +X 최대 f167(5.566667s, x1.171057, warrior_tip_frames.csv). 내부 1.066667s
                       confirmed = true,
                       evidence = "Audit20261209 raw: Idle f0-60(f60 0.47deg), Attack f135-201(PM 결정, f201 0.68deg), contact f167(5.567s, 내부 1.067s) PM 검끝 vertex 실측+visual 독립 동의. Hit 미확정→정지 fallback(측면 gen f229~262 상체 뒤로 젖힘+검 사선 들기, 피격/준비 의미 미확정)." },
            // 후보(미확정): raw 시트 + ProbeProjectile. 화살 렌더러 f0-110 숨김, f111 보임, f117 1프레임 꺼짐(원본 커브), f145 발사(손 이탈, 약 4.9h/s 직선),
            //  f152부터 숨김(보이는 비행 7프레임), 이후 손 복귀 없음. 몸: 손 이동 시작 f93, 화살 뽑기 f93-110, 시위 f120-144, 회수 ~f180.
            //  Attack 시작 f118 권장(f117 깜빡임 제외, 발사 내부 0.9s) — Idle 대비 자세 차가 커 크로스페이드 확인 필요. 대안 f93 시작(발사 내부 1.733s).
            //  Idle 끝 프레임은 이음새 수치(CheckSourceWindowLoop) 후 결정. Hit 없음 → 정지 fallback.
            new Spec { prefabName = "Archer",  fbx = "archor/Archor.fbx",    bodyTex = "archor/T_archor.png",     weaponTex = null,
                       // PM 확정(2026-12-09): ScanLoopEndpoints 최적 f10-90(이음새 1.32°, 진폭 4.56°, 발 0.23%, v끝 0.283°/f). 1.32° 루프 이음새는 제한으로 기록, 5회 시각 검토.
                       idleFrames = new[] { 10, 90 }, attackFrames = new[] { 118, 180 }, launchFrame = 145, projectileRenderer = "Arrow", confirmed = true,
                       evidence = "PM 확정: Idle f10-90(ScanLoop seam 1.32deg 제한 기록, 5loop 시각 검토), Attack f118-180(f117 화살 깜빡임 제외), launch f145(ProbeProjectile 손 이탈), 화살 보임 f111-151, 원본 화살 f152부터 숨김. 도달=Director 거리 계산. Hit 없음→정지 fallback." },
            // 후보(미확정): raw 0.25s + 1/30(3.3-4.7s) 시트. f99-102 휴지, f103 동작 시작, 지팡이 들기 f104-114(정점 유지 ~f122),
            //  지팡이 내리며 왼손 내밀기 f123-127, 손바닥 완전 전개 f128-141 유지, 휴지 복귀 ~f165. 발사(시전) 후보 f127±1. 발사체 메시 없음(Director 절차 발사체).
            //  Idle 끝은 CheckSourceWindowLoop("Magicion",0,98) 이음새 수치 후 결정. Hit 없음 → 정지 fallback.
            new Spec { prefabName = "Mage",    fbx = "magicion/Magicion.fbx",bodyTex = "magicion/T_magicion.png", weaponTex = "magicion/T_STAFF.jpg",
                       // PM 확정(2026-12-09): Idle f0-90(WindowLoop seam 0.24°, 진폭 10.85°, v끝 8.3°/s, 발 0.18%; f0-98은 시전 혼입으로 기각).
                       idleFrames = new[] { 0, 90 }, attackFrames = new[] { 102, 165 }, launchFrame = 127, confirmed = true,
                       evidence = "PM 확정: Idle f0-90(WindowLoop seam 0.24deg), Attack f102-165, launch f127(1/30 시트 손바닥 전개 직전). 발사체 메시 없음→Director 절차 발사체. Hit 없음→정지 fallback." },
        };
        // 제외: 스킨/애니 없는 정적 버전 (Audit에서 확인만)
        static readonly string[] ExcludedStatic =
        {
            "warrior/team_20261205_Warrior.fbx", "archor/team_20261205_Archor_ver1.fbx", "magicion/team_20261205_Magicion_ver1.fbx"
        };

        // ───────── Build ─────────
        [MenuItem("Tools/Combat3D/Build Player Assets")]
        public static void BuildMenu() { Debug.Log(Build()); }

        /// <summary>프리팹 3종 생성. 반환: 사람이 읽는 로그(경고 포함).</summary>
        public static string Build()
        {
            var log = new StringBuilder();
            var urpLit = Shader.Find("Universal Render Pipeline/Lit");
            if (urpLit == null) throw new Exception("URP/Lit 셰이더를 찾지 못함. URP 패키지/Graphics 설정 확인.");
            EnsureFolder(OutRoot); EnsureFolder(OutRoot + "/Materials"); EnsureFolder(OutRoot + "/Clips"); EnsureFolder(OutRoot + "/Controllers");


            try
            {
                AssetDatabase.StartAssetEditing();
                foreach (var s in Specs) ConfigureImporter(s, log);
            }
            finally { AssetDatabase.StopAssetEditing(); }
            AssetDatabase.Refresh();

            foreach (var s in Specs)
            {
                try { BuildOne(s, urpLit, log); }
                catch (Exception e) { log.AppendLine($"[ERROR] {s.prefabName}: {e}"); }
            }
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            log.AppendLine("Build 완료. 구간 확정 Spec은 분리 Idle/Attack(+AttackImpact 이벤트)+MotionProfile, 미확정 Spec은 기존 fallback(정지 Idle/Hit, 전체 Take Attack).");
            return log.ToString();
        }

        static void ConfigureImporter(Spec s, StringBuilder log)
        {
            string path = $"{SourceRoot}/{s.fbx}";
            var imp = AssetImporter.GetAtPath(path) as ModelImporter;
            if (imp == null) { log.AppendLine($"[ERROR] ModelImporter 없음: {path}"); return; }
            imp.animationType = ModelImporterAnimationType.Generic;
            imp.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            imp.importAnimation = true;
            imp.optimizeGameObjects = false;      // 무기/소켓 뼈 유지
            imp.importCameras = false; imp.importLights = false;
            var clips = imp.defaultClipAnimations;
            if (clips != null && clips.Length > 0)
            {
                // 전체 Take는 원본 이름 그대로 보존(감사/대조용). 확정 구간이 있으면 같은 Take에서 분리 클립을 추가한다(원본 바이트 불변).
                foreach (var c in clips) Lock(c, false);
                var list = new List<ModelImporterClipAnimation>(clips);
                var src = clips[0];
                if (s.idleFrames != null) list.Add(Split(src, s.prefabName + "_Idle", s.idleFrames, true, -1));
                if (s.attackFrames != null) list.Add(Split(src, s.prefabName + "_Attack", s.attackFrames, false, s.contactFrame));
                if (s.hitFrames != null) list.Add(Split(src, s.prefabName + "_Hit", s.hitFrames, false, -1));
                clips = list.ToArray();
                if (!SameClips(imp.clipAnimations, clips)) imp.clipAnimations = clips;
            }
            imp.SaveAndReimport();
            log.AppendLine($"[Import] {s.prefabName}: Generic/CreateFromThisModel, root lock, clips={(clips == null ? 0 : clips.Length)} " +
                string.Join(",", (clips ?? new ModelImporterClipAnimation[0]).Select(c => $"{c.name}[{c.firstFrame}-{c.lastFrame}]")));
        }

        static void Lock(ModelImporterClipAnimation c, bool loop)
        {
            c.loopTime = loop; c.loopPose = false; // loopPose(끝→시작 블렌드)는 원본 자세를 바꾸므로 끔
            c.lockRootRotation = true; c.lockRootHeightY = true; c.lockRootPositionXZ = true; // root 이동 pose에 고정
            c.keepOriginalOrientation = true; c.keepOriginalPositionY = true; c.keepOriginalPositionXZ = true;
        }

        static ModelImporterClipAnimation Split(ModelImporterClipAnimation src, string name, int[] range, bool loop, int contactFrame)
        {
            var c = new ModelImporterClipAnimation
            {
                name = name, takeName = src.takeName, firstFrame = range[0], lastFrame = range[1],
                wrapMode = loop ? WrapMode.Loop : WrapMode.Once,
            };
            // 새 인스턴스는 내부 배열이 null이라 events/curves getter 자체가 ArgumentNullException을 던진다(Importer setter도 읽음) → 즉시 빈 배열.
            c.events = Array.Empty<AnimationEvent>();
            c.curves = Array.Empty<ClipAnimationInfoCurve>();
            Lock(c, loop);
            if (contactFrame >= range[0] && contactFrame <= range[1] && range[1] > range[0])
                // 시각 임팩트 신호(Relay→Actor.ImpactEventCount). 확정은 Director once-guard가 한 번만.
                c.events = new[] { new AnimationEvent { functionName = "AttackImpact", time = (contactFrame - range[0]) / (float)(range[1] - range[0]) } };
            return c;
        }

        // events getter는 내부 배열 null이면 ArgumentNullException을 던진다('??'로 못 막음). 비교/기록은 이 경로만 사용.
        public static AnimationEvent[] SafeEvents(ModelImporterClipAnimation c)
        {
            if (c == null) return Array.Empty<AnimationEvent>();
            try { return c.events ?? Array.Empty<AnimationEvent>(); }
            catch (ArgumentNullException) { return Array.Empty<AnimationEvent>(); }
        }

        static bool SameClips(ModelImporterClipAnimation[] a, ModelImporterClipAnimation[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i].name != b[i].name || a[i].firstFrame != b[i].firstFrame || a[i].lastFrame != b[i].lastFrame || a[i].loopTime != b[i].loopTime) return false;
                var evA = SafeEvents(a[i]); var evB = SafeEvents(b[i]);
                if (evA.Length != evB.Length) return false;
                for (int e = 0; e < evA.Length; e++) if (evA[e].functionName != evB[e].functionName || Mathf.Abs(evA[e].time - evB[e].time) > 1e-5f) return false;
            }
            return true;
        }

        static void BuildOne(Spec s, Shader urpLit, StringBuilder log)
        {
            string fbxPath = $"{SourceRoot}/{s.fbx}";
            var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            if (fbx == null) throw new Exception("FBX 로드 실패: " + fbxPath);
            var all = LoadClips(fbxPath);
            var full = all.FirstOrDefault(c => !c.name.StartsWith(s.prefabName + "_")) ?? all.FirstOrDefault();
            var splitIdle = all.FirstOrDefault(c => c.name == s.prefabName + "_Idle");
            var splitAttack = all.FirstOrDefault(c => c.name == s.prefabName + "_Attack");
            var splitHit = all.FirstOrDefault(c => c.name == s.prefabName + "_Hit");
            var attack = splitAttack ?? full;
            if (attack == null) throw new Exception("FBX에 애니메이션 클립 없음: " + fbxPath);
            if (s.attackFrames != null && splitAttack == null) log.AppendLine($"[WARN] {s.prefabName}: 분리 Attack 클립 없음 → 전체 Take 사용");
            var avatar = AssetDatabase.LoadAllAssetsAtPath(fbxPath).OfType<Avatar>().FirstOrDefault();
            if (avatar == null || !avatar.isValid) log.AppendLine($"[WARN] {s.prefabName}: Avatar 없음/무효");
            // Idle/Hit = Attack 클립 frame 0 자세 고정. (원인: 클립은 renderer/뼈 scale 커브(예 0.002)를 가져
            // 인스턴스 기본 자세(scale 1, 높이 ~500)와 단위가 다르다. 기본 자세로 정규화하면 클립 재생 시 500배 작아진다.)
            // 분리 클립이 있으면 그것을, 없으면 기존 frame0 정지 fallback(정지 자세는 새 Idle 추출 아님).
            var idle = splitIdle != null ? splitIdle : MakeHoldClip(OutRoot + $"/Clips/{s.prefabName}_Idle_Frame0Hold.anim", $"{s.prefabName}_Idle_Frame0Hold", full, 1f, true);
            var hit = splitHit != null ? splitHit : MakeHoldClip(OutRoot + $"/Clips/{s.prefabName}_Hit_Fallback_Frame0Hold.anim", $"{s.prefabName}_Hit_Fallback_Frame0Hold", full, HitFallbackDuration, false);
            log.AppendLine($"[Clips] {s.prefabName}: Idle={idle.name}({idle.length:F3}s) Attack={attack.name}({attack.length:F3}s) Hit={hit.name}({hit.length:F3}s)");

            // 계층: Root → Pivot(정규화) → Model(FBX, Animator)
            var root = new GameObject(s.prefabName);
            var pivot = new GameObject("Pivot"); pivot.transform.SetParent(root.transform, false);
            var model = (GameObject)PrefabUtility.InstantiatePrefab(fbx);
            model.name = "Model"; model.transform.SetParent(pivot.transform, false);

            // 재질 (FBX 내장 재질 이름 → 텍스처 매핑 → URP/Lit)
            var matMap = new Dictionary<string, Material>();
            foreach (var r in model.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials; var changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    var src = mats[i]; string srcName = src != null ? src.name : "null";
                    string key = r.name + "|" + srcName;
                    if (!matMap.TryGetValue(key, out var mat))
                    {
                        mat = MakeMaterial(s, r, src, srcName, urpLit, log);
                        matMap[key] = mat;
                    }
                    mats[i] = mat; changed = true;
                }
                if (changed) r.sharedMaterials = mats;
            }

            // 정규화: 정면 yaw → 높이 TargetHeight, 바닥 y=0, xz 중심 0
            pivot.transform.localRotation = Quaternion.Euler(0, s.yawToPlusX, 0);
            var rawB = BindPoseBounds(root); // 참고용: 클립 적용 전 기본 자세(실제 재생 크기 아님)
            full.SampleAnimation(model, 0f); // 전체 Take frame 0(휴지) 자세로 측정 — 분리 Attack 시작 자세로 재면 크기가 바뀐다
            var b = BindPoseBounds(root);
            log.AppendLine($"[Measure] {s.prefabName}: 기본자세 size={rawB.size:F4} / Attack frame0 size={b.size:F4}");
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                log.AppendLine($"[Measure]   renderer '{r.name}' frame0 bounds size={RendererBounds(r).size:F4} center={RendererBounds(r).center:F4} localScale={r.transform.localScale:F5} lossy={r.transform.lossyScale:F5}");
            float h = Mathf.Max(b.size.y, 1e-4f);
            float k = TargetHeight / h;
            pivot.transform.localScale = Vector3.one * k;
            pivot.transform.localPosition = new Vector3(-b.center.x * k, -b.min.y * k, -b.center.z * k);
            { var fb = BindPoseBounds(root); // 정규화 후 실제 월드 bounds 재측정
              log.AppendLine($"[Verify] {s.prefabName}: 정규화 후 frame0 world size={fb.size:F3} min.y={fb.min.y:F3}");
              if (Mathf.Abs(fb.size.y - TargetHeight) > 0.05f || Mathf.Abs(fb.min.y) > 0.05f) log.AppendLine($"[WARN] {s.prefabName}: 높이/바닥이 목표와 다름"); }
            log.AppendLine($"[Norm] {s.prefabName}: 원본 bounds size={b.size:F3}, scale={k:F4}, yaw={s.yawToPlusX}{(s.yawConfirmed ? "" : " (정면 미확인 가정)")}");

            // Animator
            var anim = model.GetComponent<Animator>() ?? model.AddComponent<Animator>();
            anim.avatar = avatar; anim.applyRootMotion = false;
            anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            anim.runtimeAnimatorController = BuildController(s.prefabName, idle, attack, hit);

            ApplyProfile(s, root, fbxPath, splitIdle, splitAttack, hit, log);

            string prefabPath = $"{OutRoot}/{s.prefabName}.prefab";
            PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            UnityEngine.Object.DestroyImmediate(root);
            log.AppendLine($"[Prefab] {prefabPath} (attack clip='{attack.name}' {attack.length:F3}s)");
        }

        // 분리 Attack이 있을 때만 MotionProfile 연결(있으면 Director가 원본초 attackStart 대신 0+profile 초 사용). 없으면 제거.
        static void ApplyProfile(Spec s, GameObject root, string fbxPath, AnimationClip splitIdle, AnimationClip splitAttack, AnimationClip hit, StringBuilder log)
        {
            var prof = root.GetComponent<CombatMotionProfile>();
            if (splitAttack == null) { if (prof != null) UnityEngine.Object.DestroyImmediate(prof, true); return; }
            {
                float fps = 30f;
                if (prof == null) prof = root.AddComponent<CombatMotionProfile>();
                prof.sourceFbx = fbxPath; prof.sourceFps = fps;
                prof.attackSourceFrames = new Vector2Int(s.attackFrames[0], s.attackFrames[1]);
                prof.attackContactSourceFrame = s.contactFrame;
                prof.attackDurationSeconds = splitAttack.length;
                prof.attackLaunchSeconds = s.launchFrame >= 0 ? (s.launchFrame - s.attackFrames[0]) / fps : 0f;
                prof.sourceProjectileRenderer = s.projectileRenderer ?? "";
                // 근접: 접촉 프레임. 발사체형: 발사 + 기본 비행 시간(Director가 대상 거리로 덮어쓸 수 있음).
                prof.attackImpactSeconds = s.contactFrame >= 0 ? (s.contactFrame - s.attackFrames[0]) / fps
                    : s.launchFrame >= 0 ? prof.attackLaunchSeconds + prof.projectileFlightSecondsFallback : splitAttack.length * 0.5f;
                prof.idleSourceFrames = s.idleFrames != null ? new Vector2Int(s.idleFrames[0], s.idleFrames[1]) : new Vector2Int(-1, -1);
                prof.idleIsMovingSource = splitIdle != null;
                prof.hitSourceFrames = s.hitFrames != null ? new Vector2Int(s.hitFrames[0], s.hitFrames[1]) : new Vector2Int(-1, -1);
                prof.hitDurationSeconds = hit.length;
                prof.evidence = s.evidence;
                log.AppendLine($"[Profile] {s.prefabName}: impact={prof.attackImpactSeconds:F3}s launch={prof.attackLaunchSeconds:F3}s dur={prof.attackDurationSeconds:F3}s hit={prof.hitDurationSeconds:F3}s");
            }
        }

        // ───────── UpdateAnimations (기존 prefab/재질/정규화 보존, 애니 참조만 갱신) ─────────
        [MenuItem("Tools/Combat3D/Update Warrior Animations Only")]
        public static void BuildWarriorOnlyMenu() { Debug.Log(BuildWarriorOnly()); }

        /// <summary>전사만: Importer 분리 클립 설정 → 기존 Controller(GUID 유지) state motion 교체 → 기존 prefab에 Profile만 갱신.</summary>
        public static string BuildWarriorOnly() { return UpdateAnimations("Warrior"); }

        /// <summary>플레이어 3종 순서대로. 구간 미확정 Spec은 SKIP(변경 없음).</summary>
        public static string UpdateAllPlayers() { return string.Join("\n", Specs.Select(x => UpdateAnimations(x.prefabName))); }

        /// <summary>prefab 재생성 없음. 재질·Pivot 정규화·사용자 prefab 수정은 건드리지 않는다. 컨트롤러/prefab이 없으면 중단(전체 Build 필요).</summary>
        public static string UpdateAnimations(string prefabName) { return UpdateAnimations(prefabName, false); }

        public static string UpdateAnimations(string prefabName, bool force)
        {
            var log = new StringBuilder();
            var s = Specs.FirstOrDefault(x => x.prefabName == prefabName);
            if (s == null) return "[ERROR] Spec 없음: " + prefabName;
            if (s.idleFrames == null && s.attackFrames == null && s.hitFrames == null)
                return $"[SKIP] {prefabName}: 원본 구간 미확정 → Importer/Controller/Prefab 변경 없음(기존 fallback 유지).";
            if (!s.confirmed && !force)
                return $"[SKIP] {prefabName}: 후보 구간(confirmed=false) → 변경 없음. 확인 후 Spec.confirmed=true 또는 UpdateAnimations(\"{prefabName}\", true).";
            string fbxPath = $"{SourceRoot}/{s.fbx}";
            string ctlPath = $"{OutRoot}/Controllers/{s.prefabName}.controller";
            string prefabPath = $"{OutRoot}/{s.prefabName}.prefab";
            var ctl = AssetDatabase.LoadAssetAtPath<AnimatorController>(ctlPath);
            if (ctl == null || AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath) == null)
                return $"[ABORT] 기존 controller/prefab 없음({ctlPath}, {prefabPath}). 전체 Build 필요.";
            string ctlGuid = AssetDatabase.AssetPathToGUID(ctlPath), prefabGuid = AssetDatabase.AssetPathToGUID(prefabPath);

            ConfigureImporter(s, log); // 분리 클립 추가(전체 Take 보존). 설정이 같으면 clipAnimations 미변경.
            var all = LoadClips(fbxPath);
            var full = all.FirstOrDefault(c => !c.name.StartsWith(s.prefabName + "_")) ?? all.FirstOrDefault();
            var splitIdle = all.FirstOrDefault(c => c.name == s.prefabName + "_Idle");
            var splitAttack = all.FirstOrDefault(c => c.name == s.prefabName + "_Attack");
            var splitHit = all.FirstOrDefault(c => c.name == s.prefabName + "_Hit");
            if (s.attackFrames != null && splitAttack == null) log.AppendLine("[WARN] 분리 Attack 클립 생성 실패 → Attack state 유지");

            // Controller: state motion만 교체. 미확정 state는 기존 motion 유지(Hit fallback 등).
            var sm = ctl.layers[0].stateMachine;
            AnimationClip hitNow = null;
            foreach (var cs in sm.states)
            {
                var st = cs.state;
                if (st.name == "Idle" && splitIdle != null) { log.AppendLine($"[State] Idle: {(st.motion ? st.motion.name : "null")} → {splitIdle.name} ({splitIdle.length:F3}s)"); st.motion = splitIdle; }
                else if (st.name == "Attack" && splitAttack != null) { log.AppendLine($"[State] Attack: {(st.motion ? st.motion.name : "null")} → {splitAttack.name} ({splitAttack.length:F3}s)"); st.motion = splitAttack; }
                else if (st.name == "Hit")
                {
                    if (splitHit != null) { log.AppendLine($"[State] Hit: {(st.motion ? st.motion.name : "null")} → {splitHit.name}"); st.motion = splitHit; }
                    else log.AppendLine($"[State] Hit: 유지 {(st.motion ? st.motion.name : "null")} (원본 Hit 미확정 → 정지 fallback 명시)");
                    hitNow = st.motion as AnimationClip;
                }
            }
            EditorUtility.SetDirty(ctl);

            // Prefab: Profile 컴포넌트만 갱신. 다른 컴포넌트/재질/Transform은 그대로.
            var root = PrefabUtility.LoadPrefabContents(prefabPath);
            try
            {
                ApplyProfile(s, root, fbxPath, splitIdle, splitAttack, hitNow != null ? hitNow : (splitHit ?? full), log);
                var an = root.GetComponentInChildren<Animator>(true);
                if (an != null && an.runtimeAnimatorController != ctl) log.AppendLine("[WARN] prefab Animator가 다른 controller를 참조: " + (an.runtimeAnimatorController ? AssetDatabase.GetAssetPath(an.runtimeAnimatorController) : "null") + " (변경 안 함)");
                PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
            AssetDatabase.SaveAssets();

            bool guidOk = AssetDatabase.AssetPathToGUID(ctlPath) == ctlGuid && AssetDatabase.AssetPathToGUID(prefabPath) == prefabGuid;
            log.AppendLine($"[GUID] controller {ctlGuid} prefab {prefabGuid} → {(guidOk ? "유지" : "변경됨!")}");
            if (splitAttack != null)
            {
                var ev = AnimationUtility.GetAnimationEvents(splitAttack);
                log.AppendLine($"[Check] {splitAttack.name} len={splitAttack.length:F3}s events=" + string.Join(",", ev.Select(e => $"{e.functionName}@{e.time:F3}s")));
            }
            if (splitIdle != null) log.AppendLine($"[Check] {splitIdle.name} len={splitIdle.length:F3}s loop={splitIdle.isLooping}");
            return log.ToString();
        }

        static Material MakeMaterial(Spec s, Renderer r, Material src, string srcName, Shader urpLit, StringBuilder log)
        {
            Texture2D tex = null; string why; Color flatColor = new Color(0.55f, 0.5f, 0.45f, 1f);
            // 1) FBX 내장 재질이 프로젝트 안 텍스처로 해석되었으면 그것을 사용
            var emb = src != null && src.HasProperty("_MainTex") ? src.GetTexture("_MainTex") as Texture2D
                    : src != null && src.HasProperty("_BaseMap") ? src.GetTexture("_BaseMap") as Texture2D : null;
            string embPath = emb != null ? AssetDatabase.GetAssetPath(emb) : null;
            if (!string.IsNullOrEmpty(embPath) && embPath.StartsWith(SourceRoot)) { tex = emb; why = "FBX 내장 참조"; }
            else
            {
                // 2) FBX 재질 이름(실측: warrior/"Duo Sword - *", STAFF, Bow_*/Arrow_*)으로만 판정. 렌더러 이름은 섞여 오판하므로 쓰지 않는다.
                string hay = srcName.ToLowerInvariant();
                bool weapon = WeaponKeywords.Any(w => hay.Contains(w));
                if (!weapon) { tex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{SourceRoot}/{s.bodyTex}"); why = "본체 재질→본체 텍스처(추정)"; }
                else if (s.weaponTex != null) { tex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{SourceRoot}/{s.weaponTex}"); why = "무기 재질 이름→무기 텍스처(추정)"; }
                else { tex = null; why = "무기 재질이나 제공 텍스처 없음(Archer 활/화살): 텍스처 없이 단색"; }
            }
            if (tex == null && src != null) // 단색 재질: 원본 재질 색이 읽히면 사용, 아니면 회색
            {
                foreach (var prop in new[] { "_BaseColor", "_Color", "_BaseColorTint", "_base_color" })
                    if (src.HasProperty(prop)) { flatColor = src.GetColor(prop); break; }
            }
            if (tex == null) log.AppendLine($"[WARN] {s.prefabName}/{r.name}/{srcName}: 텍스처 해석 실패");
            string safe = string.Concat((r.name + "_" + srcName).Select(c => char.IsLetterOrDigit(c) ? c : '_'));
            string path = $"{OutRoot}/Materials/{s.prefabName}_{safe}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null) { mat = new Material(urpLit); AssetDatabase.CreateAsset(mat, path); }
            mat.shader = urpLit;
            mat.SetColor("_BaseColor", tex != null ? Color.white : flatColor);
            mat.SetTexture("_BaseMap", tex);
            mat.SetFloat("_Metallic", 0f); mat.SetFloat("_Smoothness", DefaultSmoothness);
            mat.SetFloat("_Surface", 0f); // Opaque
            EditorUtility.SetDirty(mat);
            log.AppendLine($"[Mat] {s.prefabName}: renderer='{r.name}' fbxMat='{srcName}' → {(tex ? tex.name : "NONE")} [{why}]");
            return mat;
        }

        static AnimatorController BuildController(string name, AnimationClip idle, AnimationClip attack, AnimationClip hit)
        {
            string path = $"{OutRoot}/Controllers/{name}.controller";
            // GUID 보존: 기존 컨트롤러가 있으면 지우지 않고 내용만 비운 뒤 재구성.
            var c = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            if (c == null) c = AnimatorController.CreateAnimatorControllerAtPath(path);
            else
            {
                foreach (var p in c.parameters.ToArray()) c.RemoveParameter(p);
                var old = c.layers[0].stateMachine;
                foreach (var at in old.anyStateTransitions.ToArray()) old.RemoveAnyStateTransition(at);
                foreach (var st in old.states.ToArray()) old.RemoveState(st.state);
            }
            c.AddParameter("Attack", AnimatorControllerParameterType.Trigger);
            c.AddParameter("Hit", AnimatorControllerParameterType.Trigger);
            var sm = c.layers[0].stateMachine;
            var sIdle = sm.AddState("Idle"); sIdle.motion = idle;
            var sAtk = sm.AddState("Attack"); sAtk.motion = attack;
            var sHit = sm.AddState("Hit"); sHit.motion = hit;
            sm.defaultState = sIdle;
            // Attack/Hit: 트리거 진입, 종료 시 Idle 복귀. Hit은 공격 중에도 끼어든다(AnyState).
            var t = sIdle.AddTransition(sAtk); t.AddCondition(AnimatorConditionMode.If, 0, "Attack"); t.hasExitTime = false; t.duration = 0.05f;
            var h = sm.AddAnyStateTransition(sHit); h.AddCondition(AnimatorConditionMode.If, 0, "Hit"); h.hasExitTime = false; h.duration = 0.02f; h.canTransitionToSelf = false;
            foreach (var st in new[] { sAtk, sHit })
            { var back = st.AddTransition(sIdle); back.hasExitTime = true; back.exitTime = 1f; back.duration = 0.05f; }
            return c;
        }

        // src 클립 frame 0 값을 length 동안 유지하는 클립(동작 없음, 자세 고정). 스케일 커브 포함 → 크기 일관.
        static AnimationClip MakeHoldClip(string path, string name, AnimationClip src, float length, bool loop)
        {
            // GUID 보존: 기존 클립이 있으면 커브만 비우고 재사용.
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            bool isNew = clip == null;
            if (isNew) clip = new AnimationClip { name = name }; else clip.ClearCurves();
            foreach (var bind in AnimationUtility.GetCurveBindings(src))
            {
                var c = AnimationUtility.GetEditorCurve(src, bind);
                if (c == null) continue;
                float v = c.Evaluate(0f);
                var hold = new AnimationCurve(new Keyframe(0f, v), new Keyframe(length, v));
                for (int i = 0; i < hold.length; i++) { AnimationUtility.SetKeyLeftTangentMode(hold, i, AnimationUtility.TangentMode.Constant); AnimationUtility.SetKeyRightTangentMode(hold, i, AnimationUtility.TangentMode.Constant); }
                AnimationUtility.SetEditorCurve(clip, bind, hold);
            }
            clip.frameRate = src.frameRate;
            if (isNew) AssetDatabase.CreateAsset(clip, path);
            var set = AnimationUtility.GetAnimationClipSettings(clip); set.loopTime = loop; AnimationUtility.SetAnimationClipSettings(clip, set);
            clip.wrapMode = loop ? WrapMode.Loop : WrapMode.Once;
            EditorUtility.SetDirty(clip);
            return clip;
        }

        static List<AnimationClip> LoadClips(string fbxPath) =>
            AssetDatabase.LoadAllAssetsAtPath(fbxPath).OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__")).ToList();

        // ───────── 계측 공통 ─────────
        // 현재 자세 그대로의 월드 bounds.
        // 스킨드: BakeMesh(useScale:false) 결과는 이미 renderer.lossyScale이 적용된 물리 크기(PM 실측: Warrior smr lossy 0.003425 → bake(false) h=1.7329,
        // renderer.bounds h=1.7446; bake(true)는 원본 단위 506). 따라서 위치/회전만 적용하고 scale을 다시 곱하지 않는다.
        // 비스킨드 MeshRenderer는 r.bounds(전체 행렬 반영)를 그대로 사용.
        static Bounds RendererBounds(Renderer r)
        {
            if (r is SkinnedMeshRenderer smr && smr.sharedMesh != null)
            {
                var m = new Mesh(); smr.BakeMesh(m, false);
                var mb = TransformBounds(m.bounds, Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one));
                UnityEngine.Object.DestroyImmediate(m);
                return mb;
            }
            return r.bounds;
        }

        static Bounds BindPoseBounds(GameObject go)
        {
            bool has = false; var b = new Bounds();
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
            {
                var x = RendererBounds(r);
                if (!has) { b = x; has = true; } else b.Encapsulate(x);
            }
            return has ? b : new Bounds(go.transform.position, Vector3.one);
        }

        static Bounds TransformBounds(Bounds lb, Matrix4x4 m)
        {
            var wb = new Bounds(m.MultiplyPoint3x4(lb.center), Vector3.zero);
            for (int i = 0; i < 8; i++)
                wb.Encapsulate(m.MultiplyPoint3x4(lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
            return wb;
        }

        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }

        // ───────── Audit ─────────
        [Serializable] public class ClipInfo { public string name; public float length, frameRate; public bool loopTime; public int frames; public float rootDeltaMax; public string rootDeltaNote; public List<string> sampledBoundsSize = new List<string>(); public float maxBoundsGrowthVsBind; }
        [Serializable] public class RendererInfo { public string name, type, mesh, rootBone, parent; public int tris, verts, bones; public string[] materials, textures; }
        [Serializable] public class FbxAudit
        {
            public string path, role; public bool exists, excludedStatic;
            public string animationType, avatarValid, importError;
            public int meshCount, skinnedCount, triangles, materialCount, boneCount;
            public string bindBoundsUnsampledSize, bindBoundsSize, bindBoundsMin, forwardHint;
            public List<RendererInfo> renderers = new List<RendererInfo>();
            public List<ClipInfo> clips = new List<ClipInfo>();
            public List<string> notes = new List<string>();
        }
        [Serializable] class AuditReport { public string generated; public string unityVersion; public bool urpLitFound; public List<FbxAudit> items = new List<FbxAudit>(); }

        [MenuItem("Tools/Combat3D/Audit Player Assets")]
        public static void AuditMenu() { Debug.Log(Audit()); }

        /// <summary>FBX 6개(플레이어3 + 정적3) 계측 JSON. save=true면 Generated/Players/PlayerAudit.json에도 기록.</summary>
        public static string Audit(bool save = true)
        {
            var rep = new AuditReport { generated = DateTime.Now.ToString("s"), unityVersion = Application.unityVersion, urpLitFound = Shader.Find("Universal Render Pipeline/Lit") != null };
            foreach (var s in Specs) rep.items.Add(AuditOne($"{SourceRoot}/{s.fbx}", s.prefabName, false));
            foreach (var p in ExcludedStatic) rep.items.Add(AuditOne($"{SourceRoot}/{p}", "excluded-static", true));
            string json = JsonUtility.ToJson(rep, true);
            if (save)
            {
                EnsureFolder(OutRoot);
                File.WriteAllText(OutRoot + "/PlayerAudit.json", json);
                AssetDatabase.ImportAsset(OutRoot + "/PlayerAudit.json");
            }
            return json;
        }

        static FbxAudit AuditOne(string path, string role, bool excluded)
        {
            var a = new FbxAudit { path = path, role = role, excludedStatic = excluded };
            var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            a.exists = fbx != null;
            if (!a.exists) { a.importError = "로드 실패"; return a; }
            var imp = AssetImporter.GetAtPath(path) as ModelImporter;
            if (imp != null) a.animationType = imp.animationType.ToString();
            var avatar = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Avatar>().FirstOrDefault();
            a.avatarValid = avatar == null ? "none" : avatar.isValid.ToString();

            var inst = (GameObject)UnityEngine.Object.Instantiate(fbx);
            inst.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                var bones = new HashSet<Transform>(); var mats = new HashSet<string>();
                foreach (var r in inst.GetComponentsInChildren<Renderer>(true))
                {
                    var ri = new RendererInfo { name = r.name, type = r.GetType().Name, parent = r.transform.parent ? r.transform.parent.name : "" };
                    Mesh mesh = null;
                    if (r is SkinnedMeshRenderer smr)
                    {
                        mesh = smr.sharedMesh; a.skinnedCount++;
                        ri.rootBone = smr.rootBone ? smr.rootBone.name : "";
                        ri.bones = smr.bones.Length; foreach (var bn in smr.bones) if (bn) bones.Add(bn);
                    }
                    else { var mf = r.GetComponent<MeshFilter>(); mesh = mf ? mf.sharedMesh : null;
                        // 비스킨 메시(무기 등)는 어느 뼈 아래 붙어있는지 확인
                        var p = r.transform.parent; string chain = ""; for (int d = 0; p != null && d < 6; d++, p = p.parent) chain += p.name + "<";
                        ri.rootBone = "(non-skinned) parents: " + chain;
                        if (!excluded) a.notes.Add($"비스킨 메시 '{r.name}': 부모 체인 {chain} → 무기 연결 확인 필요"); }
                    if (mesh != null) { ri.mesh = mesh.name; ri.verts = mesh.vertexCount; for (int i = 0; i < mesh.subMeshCount; i++) ri.tris += (int)(mesh.GetIndexCount(i) / 3); }
                    a.meshCount++; a.triangles += ri.tris;
                    var sm = r.sharedMaterials;
                    ri.materials = sm.Select(m => m ? m.name + " [" + (m.shader ? m.shader.name : "null") + "]" : "null").ToArray();
                    ri.textures = sm.Select(m => m != null && m.HasProperty("_MainTex") && m.GetTexture("_MainTex") ? AssetDatabase.GetAssetPath(m.GetTexture("_MainTex")) : "(none)").ToArray();
                    foreach (var m in sm) if (m) mats.Add(m.name);
                    a.renderers.Add(ri);
                }
                a.materialCount = mats.Count; a.boneCount = bones.Count;
                var clips0 = LoadClips(path);
                a.bindBoundsUnsampledSize = BindPoseBounds(inst).size.ToString("F4");
                if (clips0.Count > 0) clips0[0].SampleAnimation(inst, 0f); // 실제 재생 frame0 기준
                var b = BindPoseBounds(inst);
                a.bindBoundsSize = b.size.ToString("F3"); a.bindBoundsMin = b.min.ToString("F3");
                a.forwardHint = "원본 정면은 자동판정 불가: PM이 씬에서 눈으로 확인 후 Spec.yawToPlusX 확정";
                if (a.skinnedCount == 0) a.notes.Add("스킨드 메시 없음");

                foreach (var clip in LoadClips(path))
                {
                    var ci = new ClipInfo { name = clip.name, length = clip.length, frameRate = clip.frameRate, loopTime = clip.isLooping, frames = Mathf.RoundToInt(clip.length * clip.frameRate) };
                    var topChildren = Enumerable.Range(0, inst.transform.childCount).Select(i => inst.transform.GetChild(i)).ToArray();
                    var startPos = topChildren.Select(t => t.position).ToArray();
                    float growth = 0f, rootMax = 0f; float bindH = Mathf.Max(b.size.y, 1e-4f);
                    var bindPos = bones.Select(t => t.position).ToArray(); var boneArr = bones.ToArray();
                    foreach (float f in new[] { 0f, 0.25f, 0.5f, 0.75f, 1f })
                    {
                        clip.SampleAnimation(inst, clip.length * f);
                        var sb = BindPoseBounds(inst);
                        ci.sampledBoundsSize.Add($"{f:P0}: size={sb.size.ToString("F3")} center={sb.center.ToString("F3")}");
                        growth = Mathf.Max(growth, sb.size.magnitude / Mathf.Max(b.size.magnitude, 1e-4f));
                        // 루트급 이동: 최상위 자식 + 뼈 평균 이동
                        for (int i = 0; i < topChildren.Length; i++) rootMax = Mathf.Max(rootMax, Vector3.Distance(startPos[i], topChildren[i].position));
                        if (boneArr.Length > 0) rootMax = Mathf.Max(rootMax, Vector3.Distance(bindPos.Aggregate(Vector3.zero, (x, y) => x + y) / bindPos.Length, boneArr.Select(t => t.position).Aggregate(Vector3.zero, (x, y) => x + y) / boneArr.Length));
                    }
                    ci.maxBoundsGrowthVsBind = growth; ci.rootDeltaMax = rootMax;
                    ci.rootDeltaNote = $"월드 거리(원본 단위). 모델 높이 {bindH:F2} 대비 {rootMax / bindH:P0}. 큰 값이면 root 이동 포함(prefab은 root lock 적용)";
                    a.clips.Add(ci);
                }
                if (a.clips.Count == 0) a.notes.Add("클립 없음");
                if (a.clips.Count > 0 && !excluded) a.notes.Add("Take 구간은 전체=정식 공격 확정 아님. PM 관찰 후 구간 지정.");
            }
            catch (Exception e) { a.importError = e.ToString(); }
            finally { UnityEngine.Object.DestroyImmediate(inst); }
            return a;
        }
    }
}
#endif
