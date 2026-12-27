// 2026-12-09 애니메이션 회귀 검사 (combat-animation 소유, 실행은 PM만).
// - Preview Scene 인스턴스만 사용, finally에서 파괴. 씬/에셋 불변(GuidStability만 Builder Update를 실제 실행).
// - 결과는 작은 JSON(JsonUtility) → docs/handoff/AnimationReviewEvidence_20261209/Audit20261209/checks/. PNG 없음.
//
// PM 호출 예:
//   Combat3D.EditorTools.CombatAnimationChecks20261209.CheckAll();                   // 6종: 커브 누락/Idle 이음새/Animator 5회 루프/Attack·Hit→Idle
//   Combat3D.EditorTools.CombatAnimationChecks20261209.CheckPrefab("Assets/Art/Combat3D/Generated/Players/Warrior.prefab", 5);
//   Combat3D.EditorTools.CombatAnimationChecks20261209.GuidStability("players");     // UpdateAllPlayers 2회 → GUID/fileID/구간 대조
//   Combat3D.EditorTools.CombatAnimationChecks20261209.GuidStability("monsters");    // MonsterAssetSetup.UpdateAnimations 2회
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Combat3D.EditorTools
{
    public static class CombatAnimationChecks20261209
    {
        public static float Dt = 1f / 30f;
        public static float JumpDegAbs = 8f;        // 한 스텝 최대 회전이 이보다 크고
        public static float JumpMedianFactor = 4f;  // 같은 재생 구간 중앙값의 이 배수보다 크면 '튐' 후보
        public static float SeamPoseDegWarn = 2f;   // Idle 끝-시작 자세 차이 경고
        public static float SlipRelWarn = 0.01f;    // 발 이동(높이 대비) 경고
        public static float HeightDriftWarn = 0.05f;// 높이 변화(비율) 경고 → 스케일 문제
        public static float WeaponDriftRelWarn = 0.02f; // 손-무기 거리 변화(높이 대비) 경고
        static readonly string[] WeaponKeywords = { "sword", "staff", "bow", "arrow", "weapon", "string", "sign", "board" };

        public static readonly string[] Prefabs =
        {
            "Assets/Art/Combat3D/Generated/Players/Warrior.prefab",
            "Assets/Art/Combat3D/Generated/Players/Archer.prefab",
            "Assets/Art/Combat3D/Generated/Players/Mage.prefab",
            "Assets/Art/Combat3D/Generated/Monsters/PairHand.prefab",
            "Assets/Art/Combat3D/Generated/Monsters/Clown.prefab",
            "Assets/Art/Combat3D/Generated/Monsters/SignHolder.prefab",
        };

        static string OutDir { get { return Path.GetFullPath(Path.Combine(Application.dataPath, "../docs/handoff/AnimationReviewEvidence_20261209/Audit20261209/checks")); } }

        // ───────── 결과 형식 ─────────
        [Serializable] public class CoverageInfo { public string state, clip, clipAsset; public float length; public bool loop; public int bindings, refBindings, missingBone, missingScale, missingWeapon, missingOther; public List<string> missingSample = new List<string>(); public List<string> events = new List<string>(); }
        [Serializable] public class SeamInfo { public string clip; public float length, poseDiffEndVsStartDeg, startSpeedDegPerSec, endSpeedDegPerSec, footSlipRel, heightMinRatio, heightMaxRatio, handWeaponDriftRel; public string worstBone; public List<string> warnings = new List<string>(); }
        [Serializable] public class PlayInfo { public string run; public int steps; public bool animatorAdvanced; public float maxStepDeg, medianStepDeg, heightMinRatio, heightMaxRatio, handWeaponDriftRel; public int loopsObserved; public bool returnedToIdle; public float returnTime; public List<string> jumps = new List<string>(); public List<string> loopBoundaryStepDeg = new List<string>(); public List<string> warnings = new List<string>(); }
        [Serializable] public class PrefabReport { public string prefab, controller, generated; public bool profile; public string profileSummary; public List<CoverageInfo> coverage = new List<CoverageInfo>(); public List<SeamInfo> seams = new List<SeamInfo>(); public List<PlayInfo> plays = new List<PlayInfo>(); public List<string> errors = new List<string>(); public List<string> warnings = new List<string>(); }

        [MenuItem("Tools/Combat3D/Animation Audit 20261209/Checks All")]
        static void CheckAllMenu() { Debug.Log(CheckAll()); }

        public static string CheckAll(int loops = 5)
        {
            var sb = new StringBuilder();
            foreach (var p in Prefabs) sb.AppendLine(CheckPrefab(p, loops));
            return sb.ToString();
        }

        /// <summary>한 prefab: 커브 누락 / Idle 이음새(원본 시간 샘플) / 실제 Animator.Update 5회 루프 / Attack→Idle / Hit→Idle.</summary>
        public static string CheckPrefab(string prefabPath, int loops = 5)
        {
            var rep = new PrefabReport { prefab = prefabPath, generated = DateTime.Now.ToString("s") };
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (prefab == null) return "[SKIP] prefab 없음 " + prefabPath;
            var prof = prefab.GetComponent<CombatMotionProfile>();
            rep.profile = prof != null;
            if (prof != null) rep.profileSummary = $"impact={prof.attackImpactSeconds:F3} launch={prof.attackLaunchSeconds:F3} dur={prof.attackDurationSeconds:F3} hit={prof.hitDurationSeconds:F3} idleMoving={prof.idleIsMovingSource} atk={prof.attackSourceFrames} contact={prof.attackContactSourceFrame} idle={prof.idleSourceFrames} hitSrc={prof.hitSourceFrames}";

            Scene scene = EditorSceneManager.NewPreviewScene();
            Mesh tmp = new Mesh();
            try
            {
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                var anim = inst.GetComponentInChildren<Animator>(true);
                var ctl = anim != null ? anim.runtimeAnimatorController as AnimatorController : null;
                if (anim == null || ctl == null) { rep.errors.Add("Animator/Controller 없음"); return Save(rep); }
                rep.controller = AssetDatabase.GetAssetPath(ctl);
                var states = ctl.layers[0].stateMachine.states.Select(s => s.state).ToArray();
                var clips = states.Where(s => s.motion is AnimationClip).ToDictionary(s => s.name, s => (AnimationClip)s.motion);

                Coverage(clips, rep);

                var target = anim.gameObject;
                var bones = target.GetComponentsInChildren<Transform>(true);
                var renderers = inst.GetComponentsInChildren<Renderer>(true).Where(r => !(r is ParticleSystemRenderer)).ToArray();
                var weapons = renderers.Where(IsWeapon).ToArray();
                var feet = bones.Where(t => t.name.IndexOf("foot", StringComparison.OrdinalIgnoreCase) >= 0 || t.name.IndexOf("toe", StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
                Transform hand = bones.FirstOrDefault(t => t.name.EndsWith("Hand_R")) ?? bones.FirstOrDefault(t => t.name.IndexOf("hand", StringComparison.OrdinalIgnoreCase) >= 0);

                // 원본 시간 샘플(Animator 끔)
                anim.enabled = false;
                if (clips.TryGetValue("Idle", out var idle)) rep.seams.Add(Seam(idle, target, inst, bones, feet, hand, weapons, renderers, tmp));
                else rep.warnings.Add("Idle state 없음");

                // 실제 Animator 재생: 새 인스턴스에서(위 Seam 샘플 자세가 Rebind 기본값으로 캡처되면 Write Defaults 결과가 왜곡됨 — 이전 버전 결함)
                UnityEngine.Object.DestroyImmediate(inst);
                inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                anim = inst.GetComponentInChildren<Animator>(true); target = anim.gameObject;
                bones = target.GetComponentsInChildren<Transform>(true);
                renderers = inst.GetComponentsInChildren<Renderer>(true).Where(r => !(r is ParticleSystemRenderer)).ToArray();
                weapons = renderers.Where(IsWeapon).ToArray();
                hand = bones.FirstOrDefault(t => t.name.EndsWith("Hand_R")) ?? bones.FirstOrDefault(t => t.name.IndexOf("hand", StringComparison.OrdinalIgnoreCase) >= 0);
                anim.enabled = true;
                anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                anim.Rebind(); anim.Update(0f);
                float idleLen = idle != null ? Mathf.Max(0.1f, idle.length) : 1f;
                rep.plays.Add(Play(anim, "Idle", idleLen * loops + Dt, inst, bones, hand, weapons, renderers, tmp, true));
                foreach (var st in new[] { "Attack", "Hit" })
                    if (clips.TryGetValue(st, out var c)) rep.plays.Add(Play(anim, st, c.length + 0.6f, inst, bones, hand, weapons, renderers, tmp, false));
                    else rep.warnings.Add(st + " state 없음");
            }
            catch (Exception e) { rep.errors.Add(e.ToString()); }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tmp);
                EditorSceneManager.ClosePreviewScene(scene);
            }
            return Save(rep);
        }

        // ───────── 커브 누락 ─────────
        static void Coverage(Dictionary<string, AnimationClip> clips, PrefabReport rep)
        {
            // 기준: 같은 원본 FBX의 전체 Take 클립(있으면) ∪ state 클립 중 binding 최대
            var refSet = new HashSet<string>();
            foreach (var c in clips.Values)
            {
                string path = AssetDatabase.GetAssetPath(c);
                if (path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
                    foreach (var other in AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().Where(x => !x.name.StartsWith("__preview__")))
                        foreach (var b in AnimationUtility.GetCurveBindings(other)) refSet.Add(Key(b));
                foreach (var b in AnimationUtility.GetCurveBindings(c)) refSet.Add(Key(b));
            }
            foreach (var kv in clips)
            {
                var c = kv.Value;
                var have = new HashSet<string>(AnimationUtility.GetCurveBindings(c).Select(Key));
                var ci = new CoverageInfo { state = kv.Key, clip = c.name, clipAsset = AssetDatabase.GetAssetPath(c), length = c.length, loop = c.isLooping, bindings = have.Count, refBindings = refSet.Count };
                foreach (var k in refSet.Where(k => !have.Contains(k)))
                {
                    string low = k.ToLowerInvariant();
                    if (WeaponKeywords.Any(w => low.Contains(w))) ci.missingWeapon++;
                    else if (k.Contains("m_LocalScale")) ci.missingScale++;
                    else if (k.Contains("m_Local")) ci.missingBone++;
                    else ci.missingOther++;
                    if (ci.missingSample.Count < 12) ci.missingSample.Add(k);
                }
                foreach (var e in AnimationUtility.GetAnimationEvents(c)) ci.events.Add(e.functionName + "@" + e.time.ToString("F3"));
                if (ci.missingBone + ci.missingScale + ci.missingWeapon > 0) rep.warnings.Add($"{kv.Key}: 커브 누락 bone={ci.missingBone} scale={ci.missingScale} weapon={ci.missingWeapon}");
                rep.coverage.Add(ci);
            }
        }

        static string Key(EditorCurveBinding b) { return b.path + "|" + b.type.Name + "|" + b.propertyName; }

        // ───────── Idle 이음새(원본 시간) ─────────
        static SeamInfo Seam(AnimationClip clip, GameObject target, GameObject inst, Transform[] bones, Transform[] feet, Transform hand, Renderer[] weapons, Renderer[] renderers, Mesh tmp)
        {
            var si = new SeamInfo { clip = clip.name, length = clip.length };
            float L = clip.length, dt = Mathf.Min(Dt, L * 0.25f);
            clip.SampleAnimation(target, 0f); var q0 = Rots(bones); var f0 = feet.Select(f => f.position).ToArray(); float h0 = Height(renderers, tmp);
            clip.SampleAnimation(target, dt); var q1 = Rots(bones);
            clip.SampleAnimation(target, L - dt); var qe1 = Rots(bones);
            clip.SampleAnimation(target, L); var qe = Rots(bones); var fe = feet.Select(f => f.position).ToArray();
            int worst; si.poseDiffEndVsStartDeg = MaxAngle(q0, qe, out worst); si.worstBone = worst >= 0 ? bones[worst].name : "";
            si.startSpeedDegPerSec = MaxAngle(q0, q1, out _) / dt;
            si.endSpeedDegPerSec = MaxAngle(qe1, qe, out _) / dt;
            float slip = 0; for (int i = 0; i < f0.Length; i++) slip = Mathf.Max(slip, Vector3.Distance(f0[i], fe[i]));
            si.footSlipRel = slip / Mathf.Max(h0, 1e-5f);
            float hMin = float.MaxValue, hMax = 0, dMin = float.MaxValue, dMax = 0;
            int n = Mathf.Max(2, Mathf.CeilToInt(L / Dt));
            for (int i = 0; i <= n; i++)
            {
                clip.SampleAnimation(target, L * i / n);
                float h = Height(renderers, tmp); hMin = Mathf.Min(hMin, h); hMax = Mathf.Max(hMax, h);
                if (hand != null && weapons.Length > 0) { float d = Vector3.Distance(hand.position, Union(weapons, tmp).center); dMin = Mathf.Min(dMin, d); dMax = Mathf.Max(dMax, d); }
            }
            si.heightMinRatio = hMin / Mathf.Max(h0, 1e-5f); si.heightMaxRatio = hMax / Mathf.Max(h0, 1e-5f);
            si.handWeaponDriftRel = dMax > 0 ? (dMax - dMin) / Mathf.Max(h0, 1e-5f) : 0;
            if (si.poseDiffEndVsStartDeg > SeamPoseDegWarn) si.warnings.Add($"끝-시작 자세 차 {si.poseDiffEndVsStartDeg:F2}° ({si.worstBone})");
            if (Mathf.Abs(si.endSpeedDegPerSec - si.startSpeedDegPerSec) > 30f) si.warnings.Add($"속도 불연속 start {si.startSpeedDegPerSec:F0} vs end {si.endSpeedDegPerSec:F0} °/s");
            if (si.footSlipRel > SlipRelWarn) si.warnings.Add($"발 미끄러짐 {si.footSlipRel:P1}");
            if (si.heightMaxRatio - si.heightMinRatio > HeightDriftWarn) si.warnings.Add($"높이 변화 {si.heightMinRatio:F3}~{si.heightMaxRatio:F3} (스케일 확인)");
            if (si.handWeaponDriftRel > WeaponDriftRelWarn) si.warnings.Add($"손-무기 거리 변화 {si.handWeaponDriftRel:P1}");
            if (si.poseDiffEndVsStartDeg < 0.01f && si.startSpeedDegPerSec < 0.01f && si.endSpeedDegPerSec < 0.01f) si.warnings.Add("정지 클립(움직임 없음): 원본 휴지 포즈 fallback, 움직이는 Idle 아님");
            return si;
        }

        // ───────── 실제 Animator 재생 ─────────
        static PlayInfo Play(Animator anim, string state, float seconds, GameObject inst, Transform[] bones, Transform hand, Renderer[] weapons, Renderer[] renderers, Mesh tmp, bool isIdle)
        {
            var pi = new PlayInfo { run = state };
            int hash = Animator.StringToHash(state), idleHash = Animator.StringToHash("Idle");
            anim.Play(hash, 0, 0f); anim.Update(0f);
            float h0 = Height(renderers, tmp);
            var prev = Rots(bones);
            var steps = new List<float>();
            var jumpCand = new List<KeyValuePair<float, string>>();
            float hMin = float.MaxValue, hMax = 0, dMin = float.MaxValue, dMax = 0;
            float lastNorm = anim.GetCurrentAnimatorStateInfo(0).normalizedTime, startNorm = lastNorm;
            int n = Mathf.CeilToInt(seconds / Dt);
            for (int i = 1; i <= n; i++)
            {
                anim.Update(Dt);
                var cur = Rots(bones);
                float step = MaxAngle(prev, cur, out int wb); prev = cur;
                steps.Add(step);
                var info = anim.GetCurrentAnimatorStateInfo(0);
                if (isIdle && info.shortNameHash == idleHash && Mathf.FloorToInt(info.normalizedTime) > Mathf.FloorToInt(lastNorm))
                { pi.loopsObserved++; pi.loopBoundaryStepDeg.Add($"loop{pi.loopsObserved}@{i * Dt:F2}s step={step:F2}°"); }
                if (!isIdle && !pi.returnedToIdle && info.shortNameHash == idleHash && !anim.IsInTransition(0)) { pi.returnedToIdle = true; pi.returnTime = i * Dt; }
                if (step > JumpDegAbs) jumpCand.Add(new KeyValuePair<float, string>(step, $"{i * Dt:F2}s {step:F1}° {bones[Mathf.Max(0, wb)].name}"));
                lastNorm = info.normalizedTime;
                if (i % 3 == 0)
                {
                    float h = Height(renderers, tmp); hMin = Mathf.Min(hMin, h); hMax = Mathf.Max(hMax, h);
                    if (hand != null && weapons.Length > 0) { float d = Vector3.Distance(hand.position, Union(weapons, tmp).center); dMin = Mathf.Min(dMin, d); dMax = Mathf.Max(dMax, d); }
                }
            }
            pi.steps = n;
            pi.animatorAdvanced = Mathf.Abs(lastNorm - startNorm) > 1e-4f || steps.Any(s => s > 1e-4f) || pi.returnedToIdle;
            if (steps.Count > 0) { pi.maxStepDeg = steps.Max(); var sorted = steps.OrderBy(x => x).ToList(); pi.medianStepDeg = sorted[sorted.Count / 2]; }
            // 중앙값 기준 튐 판정(절대 임계만 넘는 큰 동작은 Attack에서 정상일 수 있음)
            pi.jumps = jumpCand.Where(j => j.Key > pi.medianStepDeg * JumpMedianFactor).Take(10).Select(j => j.Value).ToList();
            pi.heightMinRatio = hMin / Mathf.Max(h0, 1e-5f); pi.heightMaxRatio = hMax / Mathf.Max(h0, 1e-5f);
            pi.handWeaponDriftRel = dMax > 0 ? (dMax - dMin) / Mathf.Max(h0, 1e-5f) : 0;
            if (!pi.animatorAdvanced) pi.warnings.Add("Animator가 Edit 모드에서 진행하지 않음(정지 클립이거나 Update 미반영) → Play 모드 확인 필요");
            if (!isIdle && !pi.returnedToIdle) pi.warnings.Add(state + " 후 Controller만으로 Idle 복귀 미관측(Actor 코드 복귀 경로 별도)");
            if (pi.jumps.Count > 0) pi.warnings.Add("튐 후보 " + pi.jumps.Count + "건");
            if (pi.heightMaxRatio - pi.heightMinRatio > HeightDriftWarn && isIdle) pi.warnings.Add($"Idle 높이 변화 {pi.heightMinRatio:F3}~{pi.heightMaxRatio:F3}");
            if (pi.handWeaponDriftRel > WeaponDriftRelWarn) pi.warnings.Add($"손-무기 거리 변화 {pi.handWeaponDriftRel:P1}");
            return pi;
        }

        // ───────── 분리 클립 누락 커브 검증 ─────────
        /// <summary>state 클립에 없는 binding마다: (1) 원본 전체 Take에서 그 구간 값이 상수인지, (2) 그 상수가 FBX 모델 기본값·prefab 저장값과 같은지,
        /// (3) 실제 Animator로 해당 state를 재생할 때 transform 값이 원본 Take의 대응 프레임 값과 같은지(최대 오차). 셋 다 만족해야 '상수 최적화(동일 결과)'.
        /// fullTakeName이 null이면 같은 FBX에서 가장 긴 클립.</summary>
        public static string VerifyMissingCurves(string prefabPath, string state = "Attack", string fullTakeName = null) { return VerifyMissingCurves(prefabPath, state, fullTakeName, null); }

        /// <param name="sourceFbxName">전체 Take가 다른 FBX에 있을 때(몬스터: "Spellbound_Jjakson_Attack_Hit" 등). 프레임은 분리 클립 importer firstFrame 기준.</param>
        public static string VerifyMissingCurves(string prefabPath, string state, string fullTakeName, string sourceFbxName)
        {
            var sb = new StringBuilder();
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (prefab == null) return "[SKIP] prefab 없음 " + prefabPath;
            Scene scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                var anim = inst.GetComponentInChildren<Animator>(true);
                var ctl = anim != null ? anim.runtimeAnimatorController as AnimatorController : null;
                var st = ctl?.layers[0].stateMachine.states.Select(s => s.state).FirstOrDefault(s => s.name == state);
                var clip = st?.motion as AnimationClip;
                if (clip == null) return "[SKIP] state/clip 없음 " + state;
                string clipFbx = AssetDatabase.GetAssetPath(clip);
                string fbx = sourceFbxName != null ? FindSource(sourceFbxName) : clipFbx;
                if (fbx == null) return "[ERROR] source FBX 없음 " + sourceFbxName;
                var full = AssetDatabase.LoadAllAssetsAtPath(fbx).OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__"))
                    .OrderByDescending(c => fullTakeName != null && c.name == fullTakeName).ThenByDescending(c => c.length).First();
                if (full == clip) { sb.AppendLine($"[VerifyMissing] {prefabPath} state={state}: 비교 기준 없음(전체 Take가 분리 클립 자신) → **미확인**. sourceFbxName 지정 필요."); return sb.ToString(); }
                var imp = AssetImporter.GetAtPath(clipFbx) as ModelImporter;
                var ca = imp?.clipAnimations?.FirstOrDefault(c => c.name == clip.name);
                float first = ca != null ? ca.firstFrame : 0f, fps = full.frameRate > 0 ? full.frameRate : 30f;
                sb.AppendLine($"[VerifyMissing] {prefabPath} state={state} clip={clip.name} src={full.name} range={first}-{(ca != null ? ca.lastFrame : -1)} compression={imp?.animationCompression}");

                var have = new HashSet<string>(AnimationUtility.GetCurveBindings(clip).Select(Key));
                var fullKeys = new HashSet<string>(AnimationUtility.GetCurveBindings(full).Select(Key));
                var missing = AnimationUtility.GetCurveBindings(full).Where(b => !have.Contains(Key(b))).ToArray();
                int extra = have.Count(k => !fullKeys.Contains(k));
                // 분리 클립 FBX의 계층이 원본 전체 Take 경로를 모두 가지는지(cross-FBX일 때 binding 집합 동일성 근거)
                var clipModel = AssetDatabase.LoadAssetAtPath<GameObject>(clipFbx);
                int pathMissingInClipFbx = AnimationUtility.GetCurveBindings(full).Select(b => b.path).Distinct().Count(pth => pth != "" && clipModel.transform.Find(pth) == null);
                sb.AppendLine($"  binding: 원본 전체 {fullKeys.Count} / 분리 {have.Count} / 누락 {missing.Length} / 분리에만 있음 {extra} / 원본 경로 중 분리 FBX 계층에 없는 경로 {pathMissingInClipFbx}");
                var fbxModel = AssetDatabase.LoadAssetAtPath<GameObject>(fbx);
                var target = anim.gameObject;
                int n = Mathf.RoundToInt(clip.length * fps);
                // (1)(2) 원본 상수성 + 기본값 비교
                var rows = new List<string>(); int nConst = 0, nVary = 0, nEqFbx = 0, nEqPrefab = 0;
                var groups = missing.GroupBy(b => b.path + "|" + b.propertyName.Split('.')[0]).ToList();
                foreach (var b in missing)
                {
                    var c = AnimationUtility.GetEditorCurve(full, b);
                    float mn = float.MaxValue, mx = float.MinValue;
                    for (int f = 0; f <= n; f++) { float v = c.Evaluate((first + f) / fps); mn = Mathf.Min(mn, v); mx = Mathf.Max(mx, v); }
                    float fullMin = float.MaxValue, fullMax = float.MinValue; int nf = Mathf.RoundToInt(full.length * fps);
                    for (int f = 0; f <= nf; f++) { float v = c.Evaluate(f / fps); fullMin = Mathf.Min(fullMin, v); fullMax = Mathf.Max(fullMax, v); }
                    var tf = fbxModel.transform.Find(b.path); var tp = target.transform.Find(b.path);
                    float defFbx = tf != null ? Prop(tf, b.propertyName) : float.NaN, defPrefab = tp != null ? Prop(tp, b.propertyName) : float.NaN;
                    bool cst = mx - mn < 1e-6f, eqF = Mathf.Abs(mn - defFbx) < 1e-5f, eqP = Mathf.Abs(mn - defPrefab) < 1e-5f;
                    if (cst) nConst++; else nVary++;
                    if (cst && eqF) nEqFbx++; if (cst && eqP) nEqPrefab++;
                    if (!cst || !eqP) rows.Add($"  {b.path}.{b.propertyName}: 구간[{mn:G6}..{mx:G6}] fbx기본={defFbx:G6} prefab저장={defPrefab:G6} {(cst ? "상수" : "변화!")} {(eqF ? "=fbx" : "≠fbx")} {(eqP ? "=prefab" : "≠prefab")}");
                }
                sb.AppendLine($"  누락 {missing.Length}: 구간 상수 {nConst} / 변화 {nVary} / 상수&=원본FBX기본 {nEqFbx} / 상수&=prefab저장 {nEqPrefab}");
                foreach (var r in rows.Take(20)) sb.AppendLine(r);
                if (rows.Count > 20) sb.AppendLine($"  … 문제 행 {rows.Count - 20}개 더");

                // (3) 실제 Animator 재생 값 vs 원본 Take 대응 프레임(누락 transform만)
                var probeInst = (GameObject)PrefabUtility.InstantiatePrefab(fbxModel, scene); // 원본 기준값 계산용
                foreach (var a in probeInst.GetComponentsInChildren<Animator>(true)) a.enabled = false;
                var paths = missing.Select(b => b.path).Distinct().ToArray();
                anim.enabled = true; anim.Rebind(); anim.Update(0f);
                anim.Play(Animator.StringToHash(state), 0, 0f); anim.Update(0f);
                float maxRot = 0, maxPos = 0, maxScl = 0; string worst = "";
                for (int f = 0; f < n; f++)
                {
                    if (f > 0) anim.Update(1f / fps);
                    var info = anim.GetCurrentAnimatorStateInfo(0);
                    if (info.shortNameHash != Animator.StringToHash(state) || anim.IsInTransition(0)) continue; // 진입 크로스페이드 제외
                    full.SampleAnimation(probeInst, (first + info.normalizedTime * clip.length * fps) / fps);
                    foreach (var p in paths)
                    {
                        var a = target.transform.Find(p); var o = probeInst.transform.Find(p);
                        if (a == null || o == null) continue;
                        float dr = Quaternion.Angle(a.localRotation, o.localRotation), dp = Vector3.Distance(a.localPosition, o.localPosition), ds = (a.localScale - o.localScale).magnitude;
                        if (dr > maxRot) { maxRot = dr; worst = p + " rot @" + f; }
                        maxPos = Mathf.Max(maxPos, dp); maxScl = Mathf.Max(maxScl, ds);
                    }
                }
                bool same = maxRot < 0.01f && maxPos < 1e-5f && maxScl < 1e-6f;
                sb.AppendLine($"  [Animator 재생 vs 원본] 누락 transform {paths.Length}개: maxRot={maxRot:G4}° maxPos={maxPos:G4} maxScale={maxScl:G4} worst={worst} → {(same ? "동일(상수 최적화로 판단 가능)" : "차이 있음: 실제 누락/기본값 의존")}");
            }
            catch (Exception e) { sb.AppendLine("[ERROR] " + e); }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
            Write("missing_" + Path.GetFileNameWithoutExtension(prefabPath) + "_" + state + ".txt", sb.ToString());
            return sb.ToString();
        }

        // ───────── 원본 구간 루프 후보 검사(분리 전) ─────────
        /// <summary>원본 FBX(fbxName, 확장자 없음)의 전체 Take [from..to] 프레임을 loops회 이어 샘플(끝→시작 랩).
        /// 구간 내 최대 진폭(시작 대비)으로 '움직이는 Idle' vs '휴지 포즈'(진폭 &lt; restDeg) 구분, 이음새 자세 차/속도 연속성,
        /// 랩 경계 스텝 vs 구간 내 중앙값, 발 이동을 기록. 예: ("Spellbound_Jjakson_Attack_Hit",24,32), ("Archor",0,90), ("Magicion",0,98).</summary>
        public static string CheckSourceWindowLoop(string fbxName, int from, int to, int loops = 5, float restDeg = 1f)
        {
            var sb = new StringBuilder();
            string path = AssetDatabase.FindAssets(fbxName + " t:Model", new[] { "Assets/Art/Combat3D/Source" })
                .Select(AssetDatabase.GUIDToAssetPath).FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == fbxName);
            if (path == null) return "[ERROR] FBX 없음 " + fbxName;
            var full = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__")).OrderByDescending(c => c.length).First();
            float fps = full.frameRate > 0 ? full.frameRate : 30f;
            Scene scene = EditorSceneManager.NewPreviewScene(); Mesh tmp = new Mesh();
            try
            {
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path), scene);
                foreach (var a in inst.GetComponentsInChildren<Animator>(true)) a.enabled = false;
                var bones = inst.GetComponentsInChildren<Transform>(true);
                var feet = bones.Where(t => t.name.IndexOf("foot", StringComparison.OrdinalIgnoreCase) >= 0 || t.name.IndexOf("toe", StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
                var rs = inst.GetComponentsInChildren<Renderer>(true).Where(r => !IsWeapon(r) && r.name.IndexOf("arrow", StringComparison.OrdinalIgnoreCase) < 0).ToArray();
                full.SampleAnimation(inst, from / fps);
                var q0 = Rots(bones); var f0 = feet.Select(t => t.position).ToArray(); float h = Mathf.Max(1e-5f, Height(rs, tmp));
                float amp = 0; var prev = q0; var inStep = new List<float>(); var wrapStep = new List<float>(); float slip = 0;
                for (int l = 0; l < loops; l++)
                    for (int f = (l == 0 ? from + 1 : from); f <= to; f++)
                    {
                        full.SampleAnimation(inst, f / fps);
                        var q = Rots(bones);
                        float step = MaxAngle(prev, q, out _); prev = q;
                        if (f == from) wrapStep.Add(step); else inStep.Add(step);
                        amp = Mathf.Max(amp, MaxAngle(q0, q, out _));
                        if (f == to) for (int i = 0; i < feet.Length; i++) slip = Mathf.Max(slip, Vector3.Distance(f0[i], feet[i].position) / h);
                    }
                full.SampleAnimation(inst, to / fps); float seam = MaxAngle(q0, Rots(bones), out int wb);
                full.SampleAnimation(inst, (from + 1) / fps); float vStart = MaxAngle(q0, Rots(bones), out _) * fps;
                full.SampleAnimation(inst, (to - 1) / fps); var qe1 = Rots(bones); full.SampleAnimation(inst, to / fps); float vEnd = MaxAngle(qe1, Rots(bones), out _) * fps;
                var sorted = inStep.OrderBy(x => x).ToList(); float med = sorted.Count > 0 ? sorted[sorted.Count / 2] : 0;
                string kind = amp < restDeg ? "휴지 포즈(움직이는 Idle 아님)" : "움직임 있음";
                sb.AppendLine($"[WindowLoop] {fbxName} f{from}-{to} ({(to - from) / fps:F3}s) x{loops}: 진폭 {amp:F2}° → {kind}");
                sb.AppendLine($"  이음새 끝-시작 {seam:F2}° ({(wb >= 0 ? bones[wb].name : "")}), 속도 start {vStart:F1} / end {vEnd:F1} °/s, 랩 스텝 max {(wrapStep.Count > 0 ? wrapStep.Max() : 0):F2}° vs 구간 중앙 {med:F2}° / 최대 {(sorted.Count > 0 ? sorted.Last() : 0):F2}°, 발 이동 {slip:P2}");
                if (amp >= restDeg && wrapStep.Count > 0 && wrapStep.Max() > Mathf.Max(med * JumpMedianFactor, 1f)) sb.AppendLine("  [WARN] 랩 경계 튐 후보");
            }
            catch (Exception e) { sb.AppendLine("[ERROR] " + e); }
            finally { UnityEngine.Object.DestroyImmediate(tmp); EditorSceneManager.ClosePreviewScene(scene); }
            Write($"window_{fbxName}_{from}-{to}.txt", sb.ToString());
            return sb.ToString();
        }

        // ───────── Idle 루프 끝점 탐색(분리 전, 원본 Take) ─────────
        /// <summary>[startMin..startMax] × [endMin..endMax] 모든 쌍(길이 ≥ minFrames)에 대해 이음새 자세 차(°), 속도 불일치(°/프레임),
        /// 발 이동, 구간 내 최대 스텝(공격 혼입 감지)을 계산해 점수(seam + velW·|v끝-v시작| + slipW·발이동)가 낮은 순 topN 출력.
        /// 확정은 하지 않는다: 상위 후보를 CheckSourceWindowLoop(…,5)와 시트로 재확인.
        /// 예: ScanLoopEndpoints("Magicion",0,10,30,95)  ScanLoopEndpoints("Archor",0,10,30,92)</summary>
        public static string ScanLoopEndpoints(string fbxName, int startMin, int startMax, int endMin, int endMax, int minFrames = 30, int topN = 10, float velW = 1f, float slipW = 100f)
        {
            var sb = new StringBuilder();
            string path = AssetDatabase.FindAssets(fbxName + " t:Model", new[] { "Assets/Art/Combat3D/Source" })
                .Select(AssetDatabase.GUIDToAssetPath).FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == fbxName);
            if (path == null) return "[ERROR] FBX 없음 " + fbxName;
            var full = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__")).OrderByDescending(c => c.length).First();
            float fps = full.frameRate > 0 ? full.frameRate : 30f;
            int last = Mathf.RoundToInt(full.length * fps);
            startMin = Mathf.Clamp(startMin, 0, last); endMax = Mathf.Clamp(endMax, 0, last);
            Scene scene = EditorSceneManager.NewPreviewScene(); Mesh tmp = new Mesh();
            try
            {
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path), scene);
                foreach (var a in inst.GetComponentsInChildren<Animator>(true)) a.enabled = false;
                var bones = inst.GetComponentsInChildren<Transform>(true);
                var feet = bones.Where(t => t.name.IndexOf("foot", StringComparison.OrdinalIgnoreCase) >= 0 || t.name.IndexOf("toe", StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
                var rs = inst.GetComponentsInChildren<Renderer>(true).Where(r => !IsWeapon(r) && r.name.IndexOf("arrow", StringComparison.OrdinalIgnoreCase) < 0).ToArray();
                int a0 = Mathf.Max(0, startMin - 1), a1 = Mathf.Min(last, endMax + 1), n = a1 - a0 + 1;
                var q = new Quaternion[n][]; var fp = new Vector3[n][];
                for (int i = 0; i < n; i++) { full.SampleAnimation(inst, (a0 + i) / fps); q[i] = Rots(bones); fp[i] = feet.Select(t => t.position).ToArray(); }
                full.SampleAnimation(inst, startMin / fps); float h = Mathf.Max(1e-5f, Height(rs, tmp));
                var step = new float[n]; for (int i = 1; i < n; i++) step[i] = MaxAngle(q[i - 1], q[i], out _);
                Func<int, int> I = f => f - a0;
                var rows = new List<KeyValuePair<float, string>>();
                for (int s = startMin; s <= startMax; s++)
                    for (int e = Mathf.Max(endMin, s + minFrames); e <= endMax; e++)
                    {
                        float seam = MaxAngle(q[I(s)], q[I(e)], out _);
                        float vS = I(s) + 1 < n ? step[I(s) + 1] : 0, vE = step[I(e)];
                        float slip = 0; for (int k = 0; k < feet.Length; k++) slip = Mathf.Max(slip, Vector3.Distance(fp[I(s)][k], fp[I(e)][k]) / h);
                        float maxIn = 0, amp = 0; for (int f = s + 1; f <= e; f++) { maxIn = Mathf.Max(maxIn, step[I(f)]); amp = Mathf.Max(amp, MaxAngle(q[I(s)], q[I(f)], out _)); }
                        float score = seam + velW * Mathf.Abs(vE - vS) + slipW * slip;
                        rows.Add(new KeyValuePair<float, string>(score, $"f{s}-{e} ({(e - s) / fps:F2}s) score={score:F3} seam={seam:F2}° v시작={vS:F3} v끝={vE:F3} °/f 발={slip:P2} 진폭={amp:F2}° 구간최대스텝={maxIn:F2}°"));
                    }
                // 공격 혼입 참고: 스캔 범위에서 스텝이 급증하는 첫 프레임
                var sortedSteps = step.Skip(1).OrderBy(x => x).ToList(); float med = sortedSteps.Count > 0 ? sortedSteps[sortedSteps.Count / 2] : 0;
                int onset = -1; for (int i = 2; i < n; i++) if (step[i] > Mathf.Max(1f, med * 4f)) { onset = a0 + i; break; }
                sb.AppendLine($"[ScanLoop] {fbxName} start {startMin}-{startMax} end {endMin}-{endMax} minLen {minFrames}f: 쌍 {rows.Count}개, 스텝 중앙 {med:F3}°/f, 급증 시작(공격 혼입 후보) f{onset}");
                foreach (var r in rows.OrderBy(r => r.Key).Take(topN)) sb.AppendLine("  " + r.Value);
            }
            catch (Exception e) { sb.AppendLine("[ERROR] " + e); }
            finally { UnityEngine.Object.DestroyImmediate(tmp); EditorSceneManager.ClosePreviewScene(scene); }
            Write($"scanloop_{fbxName}_{startMin}-{startMax}_{endMin}-{endMax}.txt", sb.ToString());
            return sb.ToString();
        }

        static string FindSource(string fbxName)
        {
            return AssetDatabase.FindAssets(fbxName + " t:Model", new[] { "Assets/Art/Combat3D/Source" })
                .Select(AssetDatabase.GUIDToAssetPath).FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == fbxName);
        }

        // ───────── state 재생 vs 원본 동시각 전체 비교 ─────────
        /// <summary>새 인스턴스(Rebind=prefab 저장 자세)에서 state를 실제 Animator로 재생하고, 매 스텝 원본 전체 Take(sourceFbxName, 대응 프레임 = firstFrame + 경과)를
        /// 원본 FBX 인스턴스에 샘플해 전체 본 비교. 함께: 양쪽 스텝 크기(튐이 원본 동작인지), 손-무기 거리 변화(원본도 같은지), 높이.
        /// 진입 크로스페이드 프레임은 제외. sourceFbxName null이면 state 클립의 FBX에서 가장 긴 클립.</summary>
        public static string CompareStateToSource(string prefabPath, string state, string sourceFbxName = null)
        {
            var sb = new StringBuilder();
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (prefab == null) return "[SKIP] prefab 없음 " + prefabPath;
            Scene scene = EditorSceneManager.NewPreviewScene(); Mesh tmp = new Mesh();
            try
            {
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                var anim = inst.GetComponentInChildren<Animator>(true);
                var ctl = anim != null ? anim.runtimeAnimatorController as AnimatorController : null;
                var clip = ctl?.layers[0].stateMachine.states.Select(x => x.state).FirstOrDefault(x => x.name == state)?.motion as AnimationClip;
                if (clip == null) return "[SKIP] state/clip 없음 " + state;
                string clipFbx = AssetDatabase.GetAssetPath(clip);
                string srcPath = sourceFbxName != null ? FindSource(sourceFbxName) : clipFbx;
                if (srcPath == null || !srcPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) return "[SKIP] 원본 FBX 없음(" + (srcPath ?? sourceFbxName) + ")";
                var full = AssetDatabase.LoadAllAssetsAtPath(srcPath).OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__")).OrderByDescending(c => c.length).First();
                if (full == clip) return $"[CompareState] {state}: 비교 기준 없음(전체 Take = 분리 클립 자신) → 미확인. sourceFbxName 지정 필요.";
                var imp = AssetImporter.GetAtPath(clipFbx) as ModelImporter;
                var ca = imp?.clipAnimations?.FirstOrDefault(c => c.name == clip.name) ?? (imp?.clipAnimations?.Length > 0 ? imp.clipAnimations[0] : null);
                float first = ca != null ? ca.firstFrame : 0f, fps = full.frameRate > 0 ? full.frameRate : 30f;

                var src = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(srcPath), scene);
                foreach (var a in src.GetComponentsInChildren<Animator>(true)) a.enabled = false;
                var target = anim.gameObject;
                // 같은 상대 경로의 본 쌍(원본 FBX 루트 ↔ prefab Animator 루트)
                var pairs = target.GetComponentsInChildren<Transform>(true).Where(t => t != target.transform)
                    .Select(t => new { a = t, o = src.transform.Find(AnimationUtility.CalculateTransformPath(t, target.transform)) }).Where(p => p.o != null).ToArray();
                var rA = inst.GetComponentsInChildren<Renderer>(true).Where(r => !(r is ParticleSystemRenderer)).ToArray();
                var rO = src.GetComponentsInChildren<Renderer>(true).Where(r => !(r is ParticleSystemRenderer)).ToArray();
                var wA = rA.Where(IsWeapon).ToArray(); var wO = rO.Where(IsWeapon).ToArray();
                Func<GameObject, Transform> handOf = g => g.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name.EndsWith("Hand_R") || t.name.EndsWith("RightHand"));
                var hA = handOf(target); var hO = handOf(src);

                anim.enabled = true; anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                anim.Rebind(); anim.Update(0f);                 // 새 인스턴스: prefab 저장 자세가 기본값
                int hash = Animator.StringToHash(state);
                anim.Play(hash, 0, 0f); anim.Update(0f);
                int n = Mathf.RoundToInt(clip.length * fps);
                float maxDiff = 0; string worst = ""; int compared = 0;
                var prevA = pairs.Select(p => p.a.localRotation).ToArray(); var prevO = (Quaternion[])null;
                float maxStepA = 0, maxStepO = 0; var stepRows = new List<string>();
                float dAmin = float.MaxValue, dAmax = 0, dOmin = float.MaxValue, dOmax = 0;
                float hA0 = 0, hO0 = 0;
                for (int f = 0; f <= n; f++)
                {
                    if (f > 0) anim.Update(1f / fps);
                    var info = anim.GetCurrentAnimatorStateInfo(0);
                    if (info.shortNameHash != hash) break;
                    float srcFrame = first + Mathf.Min(info.normalizedTime, 1f) * clip.length * fps;
                    full.SampleAnimation(src, srcFrame / fps);
                    var curA = pairs.Select(p => p.a.localRotation).ToArray(); var curO = pairs.Select(p => p.o.localRotation).ToArray();
                    float stepA = 0, stepO = 0; int wsA = -1;
                    for (int i = 0; i < pairs.Length; i++)
                    {
                        float sa = Quaternion.Angle(prevA[i], curA[i]); if (sa > stepA) { stepA = sa; wsA = i; }
                        if (prevO != null) stepO = Mathf.Max(stepO, Quaternion.Angle(prevO[i], curO[i]));
                    }
                    prevA = curA; prevO = curO;
                    if (anim.IsInTransition(0)) continue; // 진입 블렌드 제외
                    compared++;
                    for (int i = 0; i < pairs.Length; i++)
                    {
                        float d = Quaternion.Angle(curA[i], curO[i]);
                        if (d > maxDiff) { maxDiff = d; worst = pairs[i].a.name + " @srcF" + srcFrame.ToString("F1"); }
                    }
                    maxStepA = Mathf.Max(maxStepA, stepA); maxStepO = Mathf.Max(maxStepO, stepO);
                    if (stepA > 8f && stepRows.Count < 8) stepRows.Add($"f{f} srcF{srcFrame:F1} 재생 {stepA:F1}° vs 원본 {stepO:F1}° ({(wsA >= 0 ? pairs[wsA].a.name : "")})");
                    float hA1 = Union(rA, tmp).size.y, hO1 = Union(rO, tmp).size.y;
                    if (hA0 == 0) { hA0 = hA1; hO0 = hO1; }
                    if (hA != null && wA.Length > 0) { float d = Vector3.Distance(hA.position, Union(wA, tmp).center) / Mathf.Max(hA0, 1e-5f); dAmin = Mathf.Min(dAmin, d); dAmax = Mathf.Max(dAmax, d); }
                    if (hO != null && wO.Length > 0) { float d = Vector3.Distance(hO.position, Union(wO, tmp).center) / Mathf.Max(hO0, 1e-5f); dOmin = Mathf.Min(dOmin, d); dOmax = Mathf.Max(dOmax, d); }
                }
                bool same = maxDiff < 0.05f;
                sb.AppendLine($"[CompareState] {prefabPath} state={state} clip={clip.name} src={Path.GetFileName(srcPath)}:{full.name} firstFrame={first} 비교 프레임 {compared} 본쌍 {pairs.Length}");
                sb.AppendLine($"  전체 본 local 회전 최대 차 {maxDiff:F3}° ({worst}) → {(same ? "원본과 동일" : "원본과 다름(누락 커브/기본값 의존 확인 필요)")}");
                sb.AppendLine($"  스텝 최대: 재생 {maxStepA:F1}° / 원본 {maxStepO:F1}° → {(Mathf.Abs(maxStepA - maxStepO) < 0.5f ? "큰 스텝은 원본 동작" : "재생 쪽 스텝이 원본과 다름")}");
                foreach (var r in stepRows) sb.AppendLine("    " + r);
                if (dAmax > 0 || dOmax > 0) sb.AppendLine($"  손-무기 거리 변화(높이 대비): 재생 {(dAmax - dAmin):P1} / 원본 {(dOmax - dOmin):P1} (무기 렌더러 prefab {wA.Length}, 원본 {wO.Length}; 손 {(hA ? hA.name : "없음")})");
                if (compared == 0) sb.AppendLine("  [WARN] 비교 프레임 0 — Animator가 state에 들어가지 않음: 미확인");
            }
            catch (Exception e) { sb.AppendLine("[ERROR] " + e); }
            finally { UnityEngine.Object.DestroyImmediate(tmp); EditorSceneManager.ClosePreviewScene(scene); }
            Write("compare_" + Path.GetFileNameWithoutExtension(prefabPath) + "_" + state + ".txt", sb.ToString());
            return sb.ToString();
        }

        static float Prop(Transform t, string prop)
        {
            switch (prop)
            {
                case "m_LocalPosition.x": return t.localPosition.x; case "m_LocalPosition.y": return t.localPosition.y; case "m_LocalPosition.z": return t.localPosition.z;
                case "m_LocalRotation.x": return t.localRotation.x; case "m_LocalRotation.y": return t.localRotation.y; case "m_LocalRotation.z": return t.localRotation.z; case "m_LocalRotation.w": return t.localRotation.w;
                case "m_LocalScale.x": return t.localScale.x; case "m_LocalScale.y": return t.localScale.y; case "m_LocalScale.z": return t.localScale.z;
                default: return float.NaN;
            }
        }

        // ───────── Builder 2회 GUID/구간 유지 ─────────
        [Serializable] class Snap { public List<string> lines = new List<string>(); }

        /// <summary>which="players"|"monsters". 실제 Update API를 2회 실행(PM만). 전/1회/2회 스냅샷 비교.</summary>
        public static string GuidStability(string which)
        {
            var log = new StringBuilder();
            Func<string> run;
            if (which == "players") run = PlayerAssetSetup.UpdateAllPlayers;
            else if (which == "monsters") run = MonsterAssetSetup.UpdateAnimations;
            else return "[ERROR] which=players|monsters";
            var paths = Prefabs.Where(p => which == "players" ? p.Contains("/Players/") : p.Contains("/Monsters/")).ToArray();
            var s0 = Snapshot(paths);
            log.AppendLine("[Run1]\n" + run());
            var s1 = Snapshot(paths);
            log.AppendLine("[Run2]\n" + run());
            var s2 = Snapshot(paths);
            Diff("before→run1 (구간 확정으로 인한 변경은 정상일 수 있음)", s0, s1, log);
            Diff("run1→run2 (반드시 동일)", s1, s2, log);
            Write("guid_" + which + ".txt", log.ToString());
            return log.ToString();
        }

        static List<string> Snapshot(string[] prefabPaths)
        {
            var l = new List<string>();
            foreach (var p in prefabPaths)
            {
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(p);
                l.Add($"prefab {p} guid={AssetDatabase.AssetPathToGUID(p)}");
                if (go == null) continue;
                var an = go.GetComponentInChildren<Animator>(true);
                var ctl = an != null ? an.runtimeAnimatorController as AnimatorController : null;
                if (ctl == null) { l.Add("  controller none"); continue; }
                string cp = AssetDatabase.GetAssetPath(ctl);
                l.Add($"  controller {cp} guid={AssetDatabase.AssetPathToGUID(cp)}");
                foreach (var cs in ctl.layers[0].stateMachine.states)
                {
                    var m = cs.state.motion;
                    string id = "none";
                    if (m != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m, out string g, out long fid)) id = g + ":" + fid;
                    var clip = m as AnimationClip;
                    l.Add($"  state {cs.state.name} → {(m ? m.name : "null")} {id} len={(clip ? clip.length.ToString("F4") : "-")}");
                    if (clip != null)
                    {
                        var imp = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(clip)) as ModelImporter;
                        var ca = imp?.clipAnimations?.FirstOrDefault(c => c.name == clip.name);
                        if (ca != null) l.Add($"    range {ca.firstFrame}-{ca.lastFrame} loop={ca.loopTime} events={PlayerAssetSetup.SafeEvents(ca).Length}");
                    }
                }
                var prof = go.GetComponent<CombatMotionProfile>();
                l.Add(prof == null ? "  profile none" : $"  profile impact={prof.attackImpactSeconds:F4} dur={prof.attackDurationSeconds:F4} hit={prof.hitDurationSeconds:F4} atk={prof.attackSourceFrames} contact={prof.attackContactSourceFrame}");
            }
            return l;
        }

        static void Diff(string title, List<string> a, List<string> b, StringBuilder log)
        {
            var onlyA = a.Except(b).ToList(); var onlyB = b.Except(a).ToList();
            log.AppendLine($"[Diff] {title}: {(onlyA.Count + onlyB.Count == 0 ? "동일" : "차이 " + (onlyA.Count + onlyB.Count) + "줄")}");
            foreach (var x in onlyA) log.AppendLine("  - " + x);
            foreach (var x in onlyB) log.AppendLine("  + " + x);
        }

        // ───────── 공통 ─────────
        static Quaternion[] Rots(Transform[] bones) { var r = new Quaternion[bones.Length]; for (int i = 0; i < bones.Length; i++) r[i] = bones[i].localRotation; return r; }

        static float MaxAngle(Quaternion[] a, Quaternion[] b, out int worst)
        {
            float m = 0; worst = -1;
            for (int i = 0; i < a.Length; i++) { float d = Quaternion.Angle(a[i], b[i]); if (d > m) { m = d; worst = i; } }
            return m;
        }

        static bool IsWeapon(Renderer r)
        {
            string hay = (r.name + " " + string.Join(" ", r.sharedMaterials.Where(m => m).Select(m => m.name))).ToLowerInvariant();
            return WeaponKeywords.Any(w => hay.Contains(w));
        }

        static float Height(Renderer[] rs, Mesh tmp) { var b = Union(rs, tmp); return b.size.y; }

        // BakeMesh(false)+pos/rot: Builder PM 실측 규칙과 동일.
        static Bounds Union(IEnumerable<Renderer> rs, Mesh tmp)
        {
            bool has = false; Bounds total = new Bounds();
            foreach (var r in rs)
            {
                if (r == null) continue;
                Bounds b; Matrix4x4 m;
                if (r is SkinnedMeshRenderer smr)
                {
                    if (smr.sharedMesh == null) continue;
                    smr.BakeMesh(tmp, false); b = tmp.bounds;
                    m = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
                }
                else
                {
                    var mf = r.GetComponent<MeshFilter>(); if (mf == null || mf.sharedMesh == null) continue;
                    b = mf.sharedMesh.bounds; m = r.transform.localToWorldMatrix;
                }
                for (int i = 0; i < 8; i++)
                {
                    var p = m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
                    if (!has) { total = new Bounds(p, Vector3.zero); has = true; } else total.Encapsulate(p);
                }
            }
            return total;
        }

        static string Save(PrefabReport rep)
        {
            string name = "check_" + Path.GetFileNameWithoutExtension(rep.prefab) + ".json";
            string json = JsonUtility.ToJson(rep, true);
            bool ok = Write(name, json);
            var sb = new StringBuilder();
            sb.AppendLine($"[Check] {rep.prefab} profile={rep.profile} {(ok ? "→ checks/" + name : "(저장 실패)")}");
            foreach (var w in rep.warnings) sb.AppendLine("  [WARN] " + w);
            foreach (var s in rep.seams) foreach (var w in s.warnings) sb.AppendLine("  [SEAM] " + w);
            foreach (var p in rep.plays) { sb.AppendLine($"  [PLAY] {p.run}: advanced={p.animatorAdvanced} loops={p.loopsObserved} maxStep={p.maxStepDeg:F1}° median={p.medianStepDeg:F2}° returnIdle={p.returnedToIdle}@{p.returnTime:F2}s"); foreach (var w in p.warnings) sb.AppendLine("    [WARN] " + w); }
            foreach (var e in rep.errors) sb.AppendLine("  [ERROR] " + e);
            return sb.ToString();
        }

        static bool Write(string name, string text)
        {
            try
            {
                Directory.CreateDirectory(OutDir);
                var d = new DriveInfo(Path.GetPathRoot(OutDir));
                if (d.AvailableFreeSpace < 200L * 1024 * 1024) { Debug.LogWarning("[Checks] 디스크 부족: 쓰지 않음 " + name); return false; }
                File.WriteAllText(Path.Combine(OutDir, name), text, new UTF8Encoding(false));
                return true;
            }
            catch (Exception e) { Debug.LogWarning("[Checks] WRITE-FAIL " + name + ": " + e.Message); return false; }
        }
    }
}
#endif
