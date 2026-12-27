// 2026-12-09 원본 애니메이션 감사 + 전신 샘플 렌더 도구 (combat-animation 소유, 실행은 PM만).
// - 원본 FBX 바이트/Importer/클립/커브는 읽기만 한다. Importer·Scene·Prefab·Asset은 수정하지 않는다.
// - 모든 인스턴스/카메라/RT/임시 재질은 별도 Preview Scene에 만들고 finally에서 파괴한다(열린 씬 dirty 없음).
// - Play 불필요: Edit 모드 AnimationClip.SampleAnimation.
// - 출력은 프로젝트 밖 docs/handoff/AnimationReviewEvidence_20261209/Audit20261209 (Assets 재임포트 유발 없음).
// - 디스크 부족 대비: 쓰기 전 여유공간 확인(MinFreeMB 미만이면 중단). 본별 전체 샘플은 BoneSampleStepSeconds 간격.
//
// PM 호출 예:
//   Combat3D.EditorTools.CombatAnimationAudit20261209.Audit();
//   Combat3D.EditorTools.CombatAnimationAudit20261209.RenderSamples();           // 0.25s
//   Combat3D.EditorTools.CombatAnimationAudit20261209.RenderSamples(0.25f, "Warrior"); // 전사만
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Combat3D.EditorTools
{
    public static class CombatAnimationAudit20261209
    {
        // ───────── 조절값 ─────────
        public static long MinFreeMB = 600;                 // 이보다 여유가 적으면 파일을 쓰지 않고 중단
        public static float BoneSampleStepSeconds = 1f / 30f; // 본별 전체 샘플 간격(원본 프레임 단위). 디스크 부족 시 0.1 등으로
        public static bool WriteBoneSamples = true;         // false면 프레임 요약만
        public static float RestSpeedDegPerSec = 20f;       // 휴지 구간 힌트 임계(본 최대 회전 속도)
        public static int RestMinFrames = 6;
        public static int FrameW = 400, FrameH = 500, SheetCols = 8;
        public static bool SaveIndividualFrames = false;   // 디스크 절약: 기본은 시트만
        public static bool BakeSkinnedForRender = true;     // 매 샘플 CPU BakeMesh 표시(Edit 프레임 내 GPU 스키닝 캐시 회피)
        public static bool UnlitPreview = true;             // 원본 텍스처 그대로 Unlit 임시 재질(조명 영향 제거). false=prefab 재질+임시 조명
        public static float FrameMargin = 1.08f;
        public static float WeaponFrameReach = 0.9f;        // 몸 bounds 중심에서 (몸 높이×값) 밖으로 나간 무기/투사체 꼭짓점은 프레이밍에서 제외(날아간 화살 등)
        public static Color Background = new Color(0.32f, 0.33f, 0.36f, 1f);

        const string SourceRoot = "Assets/Art/Combat3D/Source";
        const string PlayersOut = "Assets/Art/Combat3D/Generated/Players";
        const string MonstersOut = "Assets/Art/Combat3D/Generated/Monsters";
        static readonly string[] WeaponKeywords = { "sword", "staff", "bow", "arrow", "weapon", "string", "sign", "board" };

        class Subject
        {
            public string key, role, fullTake, prefab;
            public string[] related;   // 같은 캐릭터의 다른 원본(애니/정적/기본모델) 파일명(확장자 제외, 접두 허용은 '*' 끝)
        }

        static readonly Subject[] Subjects =
        {
            new Subject { key="Warrior", role="player", fullTake="Warrior", prefab=PlayersOut+"/Warrior.prefab", related=new[]{ "team_20261205_Warrior" } },
            new Subject { key="Archer",  role="player", fullTake="Archor",  prefab=PlayersOut+"/Archer.prefab",  related=new[]{ "team_20261205_Archor_ver1" } },
            new Subject { key="Mage",    role="player", fullTake="Magicion",prefab=PlayersOut+"/Mage.prefab",    related=new[]{ "team_20261205_Magicion_ver1" } },
            new Subject { key="PairHand",  role="monster", fullTake="Spellbound_Jjakson_Attack_Hit",    prefab=MonstersOut+"/PairHand.prefab",
                related=new[]{ "Spellbound_Jjakson_Attack", "Spellbound_Jjakson_Hit", "tripo_convert_a766916b*" } },
            new Subject { key="Clown",     role="monster", fullTake="Spellbound_Jester_Attack_Hit",     prefab=MonstersOut+"/Clown.prefab",
                related=new[]{ "Spellbound_Jester_Attack", "Spellbound_Jester_Hit", "tripo_convert_f1c91324*" } },
            new Subject { key="SignHolder",role="monster", fullTake="Spellbound_SignBearer_Attack_Hit", prefab=MonstersOut+"/SignHolder.prefab",
                related=new[]{ "Spellbound_SignBearer_Attack", "Spellbound_SignBearer_Hit", "tripo_convert_bdc468d1*" } },
        };

        public static string OutDir
        {
            get { return Path.GetFullPath(Path.Combine(Application.dataPath, "../docs/handoff/AnimationReviewEvidence_20261209/Audit20261209")); }
        }

        [MenuItem("Tools/Combat3D/Animation Audit 20261209/Audit")]
        static void AuditMenu() { Debug.Log(Audit()); }
        [MenuItem("Tools/Combat3D/Animation Audit 20261209/Render Samples")]
        static void RenderMenu() { Debug.Log(RenderSamples()); }

        // =====================================================================
        // Audit
        // =====================================================================
        /// <summary>6종 원본 Take/Importer/curves/본 커브 시간별 샘플 JSON 저장. 반환: 요약 로그(파일 목록·오류 포함).</summary>
        public static string Audit() { return Audit(null); }

        public static string Audit(string onlyKey)
        {
            var log = new StringBuilder();
            if (!EnsureOutDir(log) || !CheckDisk(log)) return log.ToString();
            var summary = new Json();
            summary.Obj().Kv("generated", DateTime.Now.ToString("s")).Kv("unity", Application.unityVersion)
                .Kv("note", "원본 읽기 전용 감사. 구간 힌트는 자동 계산 후보이며 재생 확인 전 확정 아님.")
                .Key("subjects").Arr();
            foreach (var s in Subjects)
            {
                if (onlyKey != null && s.key != onlyKey) continue;
                // 대상별 JSON을 따로 만들어 성공 시에만 붙인다(중간 예외로 JSON이 깨지지 않게).
                try { var sj = new Json(); AuditSubject(s, sj, log); summary.Raw(sj.ToString()); }
                catch (Exception e) { log.AppendLine("[ERROR] " + s.key + ": " + e); summary.Obj().Kv("key", s.key).Kv("error", e.Message).End(); }
            }
            summary.End().End();
            WriteText("audit_summary.json", summary.ToString(), log);
            return log.ToString();
        }

        static void AuditSubject(Subject s, Json summary, StringBuilder log)
        {
            string fullPath = FindModel(s.fullTake);
            summary.Obj().Kv("key", s.key).Kv("role", s.role).Kv("fullTakeFbx", fullPath ?? "(missing)").Kv("prefab", s.prefab)
                .Kv("prefabExists", AssetDatabase.LoadAssetAtPath<GameObject>(s.prefab) != null);

            // 1) 파일·Importer·클립·커브
            var files = new List<string>();
            if (fullPath != null) files.Add(fullPath);
            foreach (var r in s.related) { var p = FindModel(r); if (p != null) files.Add(p); else summary.Kv("missing_" + r.TrimEnd('*'), true); }
            summary.Key("files").Arr();
            foreach (var p in files) AuditFile(p, summary);
            summary.End();

            // 2) 몬스터: Attack/Hit 분리 클립이 AttackHit 전체와 같은 원본 프레임에서 같은 값인지
            if (s.role == "monster" && fullPath != null)
            {
                summary.Key("splitVsFullTake").Arr();
                foreach (var r in s.related)
                {
                    if (r.EndsWith("*")) continue;
                    var p = FindModel(r); if (p == null) continue;
                    CompareSplitToFull(p, fullPath, summary);
                }
                summary.End();
            }

            // 3) 원본 전체 Take 프레임별 샘플(원본 FBX 인스턴스, 커브 그대로)
            if (fullPath != null)
            {
                var clip = FullTakeClip(fullPath);
                if (clip == null) summary.Kv("sampleError", "clip 없음");
                else SampleTake(s, fullPath, clip, summary, log);
            }
            summary.End();
        }

        static void AuditFile(string path, Json j)
        {
            j.Obj().Kv("path", path).Kv("guid", AssetDatabase.AssetPathToGUID(path));
            try
            {
                string abs = Path.GetFullPath(Path.Combine(Application.dataPath, "..", path));
                var fi = new FileInfo(abs);
                j.Kv("bytes", fi.Exists ? fi.Length : -1);
                if (fi.Exists) using (var sha = SHA256.Create()) using (var fs = File.OpenRead(abs))
                    j.Kv("sha256", BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant());
            }
            catch (Exception e) { j.Kv("hashError", e.Message); }

            var imp = AssetImporter.GetAtPath(path) as ModelImporter;
            if (imp != null)
            {
                j.Key("importer").Obj()
                    .Kv("animationType", imp.animationType.ToString()).Kv("avatarSetup", imp.avatarSetup.ToString())
                    .Kv("importAnimation", imp.importAnimation).Kv("optimizeGameObjects", imp.optimizeGameObjects)
                    .Kv("globalScale", imp.globalScale).Kv("useFileScale", imp.useFileScale).Kv("fileScale", imp.fileScale)
                    .Kv("materialImportMode", imp.materialImportMode.ToString())
                    .Kv("animationCompression", imp.animationCompression.ToString())
                    .Kv("animationRotationError", imp.animationRotationError).Kv("animationPositionError", imp.animationPositionError)
                    .Kv("animationScaleError", imp.animationScaleError).Kv("resampleCurves", imp.resampleCurves)
                    .Kv("motionNodeName", imp.motionNodeName ?? "");
                j.Key("takes").Arr();
                if (imp.importedTakeInfos != null)
                    foreach (var t in imp.importedTakeInfos)
                        j.Obj().Kv("name", t.name).Kv("defaultClipName", t.defaultClipName).Kv("start", t.startTime).Kv("stop", t.stopTime)
                            .Kv("bakeStart", t.bakeStartTime).Kv("bakeStop", t.bakeStopTime).Kv("sampleRate", t.sampleRate)
                            .Kv("frames", Mathf.RoundToInt((t.stopTime - t.startTime) * t.sampleRate)).End();
                j.End();
                j.Key("clipAnimations").Arr();
                foreach (var c in imp.clipAnimations ?? new ModelImporterClipAnimation[0])
                {
                    j.Obj().Kv("name", c.name).Kv("takeName", c.takeName).Kv("firstFrame", c.firstFrame).Kv("lastFrame", c.lastFrame)
                        .Kv("loopTime", c.loopTime).Kv("loopPose", c.loopPose)
                        .Kv("lockRootRotation", c.lockRootRotation).Kv("lockRootHeightY", c.lockRootHeightY).Kv("lockRootPositionXZ", c.lockRootPositionXZ)
                        .Kv("keepOriginalOrientation", c.keepOriginalOrientation).Kv("keepOriginalPositionY", c.keepOriginalPositionY)
                        .Kv("keepOriginalPositionXZ", c.keepOriginalPositionXZ);
                    j.Key("events").Arr();
                    foreach (var e in PlayerAssetSetup.SafeEvents(c)) j.Obj().Kv("time", e.time).Kv("function", e.functionName).End();
                    j.End().End();
                }
                j.End().End();
            }

            j.Key("clips").Arr();
            foreach (var clip in LoadClips(path))
            {
                j.Obj().Kv("name", clip.name).Kv("length", clip.length).Kv("frameRate", clip.frameRate)
                    .Kv("frames", Mathf.RoundToInt(clip.length * clip.frameRate)).Kv("isLooping", clip.isLooping)
                    .Kv("events", AnimationUtility.GetAnimationEvents(clip).Length);
                var binds = AnimationUtility.GetCurveBindings(clip);
                int moving = 0, scaleCurves = 0, movingScale = 0;
                var paths = new HashSet<string>();
                j.Key("curves").Arr();
                foreach (var b in binds)
                {
                    var c = AnimationUtility.GetEditorCurve(clip, b); if (c == null) continue;
                    float mn = float.MaxValue, mx = float.MinValue;
                    int n = Mathf.Max(2, Mathf.RoundToInt(clip.length * clip.frameRate) + 1);
                    for (int i = 0; i < n; i++) { float v = c.Evaluate(clip.length * i / (n - 1)); mn = Mathf.Min(mn, v); mx = Mathf.Max(mx, v); }
                    bool mov = mx - mn > 1e-5f; if (mov) moving++;
                    bool isScale = b.propertyName.StartsWith("m_LocalScale"); if (isScale) { scaleCurves++; if (mov) movingScale++; }
                    paths.Add(b.path);
                    j.Obj().Kv("path", b.path).Kv("prop", b.propertyName).Kv("type", b.type.Name).Kv("keys", c.length)
                        .Kv("v0", c.Evaluate(0f)).Kv("min", mn).Kv("max", mx).End();
                }
                j.End();
                j.Kv("curveCount", binds.Length).Kv("movingCurves", moving).Kv("scaleCurves", scaleCurves).Kv("movingScaleCurves", movingScale)
                    .Kv("animatedPaths", paths.Count)
                    .Kv("objectRefCurves", AnimationUtility.GetObjectReferenceCurveBindings(clip).Length).End();
            }
            j.End().End();
        }

        static void CompareSplitToFull(string splitPath, string fullPath, Json j)
        {
            var imp = AssetImporter.GetAtPath(splitPath) as ModelImporter;
            var split = LoadClips(splitPath).FirstOrDefault();
            var full = FullTakeClip(fullPath);
            j.Obj().Kv("split", splitPath).Kv("full", fullPath);
            if (split == null || full == null || imp == null) { j.Kv("error", "clip/importer 없음").End(); return; }
            float first = imp.clipAnimations != null && imp.clipAnimations.Length > 0 ? imp.clipAnimations[0].firstFrame : 0f;
            float fps = split.frameRate > 0 ? split.frameRate : 30f;
            var fullBinds = new HashSet<string>(AnimationUtility.GetCurveBindings(full).Select(b => b.path + "|" + b.propertyName));
            float maxDiff = 0f; string worst = ""; int compared = 0, missing = 0;
            int frames = Mathf.RoundToInt(split.length * fps);
            foreach (var b in AnimationUtility.GetCurveBindings(split))
            {
                if (!fullBinds.Contains(b.path + "|" + b.propertyName)) { missing++; continue; }
                var cs = AnimationUtility.GetEditorCurve(split, b);
                var cf = AnimationUtility.GetEditorCurve(full, b);
                if (cs == null || cf == null) continue;
                for (int f = 0; f <= frames; f++)
                {
                    float d = Mathf.Abs(cs.Evaluate(f / fps) - cf.Evaluate((f + first) / fps));
                    if (d > maxDiff) { maxDiff = d; worst = b.path + "." + b.propertyName + " @srcFrame " + (f + first); }
                }
                compared++;
            }
            j.Kv("splitFirstSourceFrame", first).Kv("splitFrames", frames).Kv("comparedCurves", compared).Kv("bindingsMissingInFull", missing)
                .Kv("maxAbsDiff", maxDiff).Kv("worst", worst)
                .Kv("note", "같은 원본 프레임 비교(Euler 커브는 각도 래핑 시 값 차가 클 수 있음)").End();
        }

        // 원본 FBX 인스턴스에 clip을 매 프레임 샘플: 요약(회전 변화·bounds·무기 위치) + 본별 로컬 TRS.
        static void SampleTake(Subject s, string fbxPath, AnimationClip clip, Json summary, StringBuilder log)
        {
            Scene scene = EditorSceneManager.NewPreviewScene();
            GameObject inst = null; Mesh tmp = new Mesh();
            try
            {
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
                inst = (GameObject)PrefabUtility.InstantiatePrefab(model, scene);
                inst.transform.position = Vector3.zero; inst.transform.rotation = Quaternion.identity; inst.transform.localScale = Vector3.one;
                var bones = inst.GetComponentsInChildren<Transform>(true).Where(t => t != inst.transform).ToArray();
                string[] bonePaths = bones.Select(t => AnimationUtility.CalculateTransformPath(t, inst.transform)).ToArray();
                var renderers = inst.GetComponentsInChildren<Renderer>(true);
                var weapons = renderers.Where(r => IsWeapon(r)).ToArray();

                int bound = AnimationUtility.GetCurveBindings(clip).Count(b => b.type == typeof(Transform) && (b.path == "" || inst.transform.Find(b.path) != null));
                int total = AnimationUtility.GetCurveBindings(clip).Count(b => b.type == typeof(Transform));

                float fps = clip.frameRate > 0 ? clip.frameRate : 30f;
                int frames = Mathf.RoundToInt(clip.length * fps);
                clip.SampleAnimation(inst, 0f);
                var rot0 = bones.Select(t => t.localRotation).ToArray();
                var prev = (Quaternion[])rot0.Clone();
                var b0 = PoseBounds(inst, tmp);
                float h0 = Mathf.Max(1e-5f, b0.size.y);

                var bonesJson = new Json();
                bonesJson.Obj().Kv("key", s.key).Kv("fbx", fbxPath).Kv("clip", clip.name).Kv("fps", fps).Kv("length", clip.length)
                    .Kv("layout", "frames[i] = [t, then per bone: px,py,pz, qx,qy,qz,qw, sx,sy,sz] (local, 원본 단위)")
                    .Key("bones").Arr(); foreach (var p in bonePaths) bonesJson.V(p); bonesJson.End().Key("frames").Arr();
                int boneEvery = Mathf.Max(1, Mathf.RoundToInt(BoneSampleStepSeconds * fps));

                var speed = new float[frames + 1];
                summary.Kv("sampleClip", clip.name).Kv("fps", fps).Kv("length", clip.length).Kv("frames", frames)
                    .Kv("transformCurvesBound", bound).Kv("transformCurvesTotal", total).Kv("bones", bones.Length)
                    .Kv("weaponRenderers", string.Join(",", weapons.Select(w => w.name)))
                    .Kv("frame0BoundsSize", V(b0.size)).Kv("frame0BoundsMin", V(b0.min))
                    .Key("perFrame").Arr();
                for (int f = 0; f <= frames; f++)
                {
                    float t = Mathf.Min(clip.length, f / fps);
                    clip.SampleAnimation(inst, t);
                    float maxVs0 = 0, maxVsPrev = 0, sumVs0 = 0; int maxBone = -1;
                    for (int i = 0; i < bones.Length; i++)
                    {
                        var q = bones[i].localRotation;
                        float a0 = Quaternion.Angle(rot0[i], q), ap = Quaternion.Angle(prev[i], q);
                        sumVs0 += a0;
                        if (a0 > maxVs0) { maxVs0 = a0; maxBone = i; }
                        if (ap > maxVsPrev) maxVsPrev = ap;
                        prev[i] = q;
                    }
                    speed[f] = f == 0 ? 0 : maxVsPrev * fps;
                    var b = PoseBounds(inst, tmp);
                    summary.Obj().Kv("f", f).Kv("t", t).Kv("maxRotVsF0", maxVs0).Kv("meanRotVsF0", bones.Length > 0 ? sumVs0 / bones.Length : 0)
                        .Kv("maxBoneVsF0", maxBone >= 0 ? bonePaths[maxBone] : "").Kv("maxRotSpeedDegPerSec", speed[f])
                        .Kv("boundsSizeRelF0", V(b.size / h0)).Kv("boundsCenterRelF0", V((b.center - b0.center) / h0));
                    if (weapons.Length > 0)
                    {
                        var wb = UnionBounds(weapons, tmp);
                        summary.Kv("weaponCenterRelF0", V((wb.center - b0.center) / h0));
                    }
                    summary.End();

                    if (WriteBoneSamples && (f % boneEvery == 0 || f == frames))
                    {
                        bonesJson.Arr().V(t);
                        foreach (var tr in bones)
                        {
                            Vector3 p = tr.localPosition, sc = tr.localScale; Quaternion q = tr.localRotation;
                            bonesJson.V(p.x).V(p.y).V(p.z).V(q.x).V(q.y).V(q.z).V(q.w).V(sc.x).V(sc.y).V(sc.z);
                        }
                        bonesJson.End();
                    }
                }
                summary.End();

                // 자동 힌트: 낮은 속도 연속 구간 / 시작 자세 근접 프레임. 확정 아님.
                summary.Key("restRunsHint").Arr();
                int runStart = -1;
                for (int f = 1; f <= frames + 1; f++)
                {
                    bool rest = f <= frames && speed[f] < RestSpeedDegPerSec;
                    if (rest && runStart < 0) runStart = f;
                    if (!rest && runStart >= 0) { if (f - runStart >= RestMinFrames) summary.Obj().Kv("from", runStart).Kv("to", f - 1).End(); runStart = -1; }
                }
                summary.End().Kv("restHintParams", "speed<" + RestSpeedDegPerSec + "deg/s, >=" + RestMinFrames + "frames");

                bonesJson.End().End();
                if (WriteBoneSamples) WriteText(s.key + "_bone_samples.json", bonesJson.ToString(), log);
                log.AppendLine($"[Audit] {s.key}: {clip.name} {clip.length:F3}s {frames}f, curves bound {bound}/{total}, weapons=[{string.Join(",", weapons.Select(w => w.name))}]");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tmp);
                if (inst != null) UnityEngine.Object.DestroyImmediate(inst);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        // =====================================================================
        // RenderSamples
        // =====================================================================
        /// <summary>6종 전체 Take를 0.25s 간격 전신 PNG(+프레임번호/원본명) + 시트 + times JSON으로 저장.</summary>
        public static string RenderSamples() { return RenderSamples(0.25f, null); }
        public static string RenderSamples(float step, string onlyKey) { return RenderSamples(step, onlyKey, true, 0f, -1f); }

        /// <param name="useGeneratedPrefab">false=원본 FBX 인스턴스(sourceRaw)에 직접 샘플.</param>
        /// <param name="from">원본 Take 초 구간 시작. to&lt;0이면 끝까지.</param>
        public static string RenderSamples(float step, string onlyKey, bool useGeneratedPrefab, float from, float to)
        {
            var log = new StringBuilder();
            if (!EnsureOutDir(log) || !CheckDisk(log)) return log.ToString();
            step = Mathf.Max(1f / 60f, step);
            var times = new Json();
            times.Obj().Kv("generated", DateTime.Now.ToString("s")).Kv("step", step).Kv("unlitPreview", UnlitPreview)
                .Kv("view", "orthographic, 카메라 -Z→+Z(게임 정면에서 본 측면), Take 전체 포즈 합집합 bounds로 고정 프레이밍").Key("takes").Arr();
            foreach (var s in Subjects)
            {
                if (onlyKey != null && s.key != onlyKey) continue;
                if (!CheckDisk(log)) break;
                try { var tj = new Json(); RenderSubject(s, step, useGeneratedPrefab, from, to, tj, log); times.Raw(tj.ToString()); }
                catch (Exception e) { log.AppendLine("[ERROR] " + s.key + ": " + e); times.Obj().Kv("key", s.key).Kv("error", e.Message).End(); }
            }
            times.End().End();
            WriteText("render_times_" + Tag(onlyKey, useGeneratedPrefab, from, to) + ".json", times.ToString(), log);
            return log.ToString();
        }

        static string Tag(string key, bool gen, float from, float to)
        {
            return (key ?? "all") + "_" + (gen ? "gen" : "raw") + (from > 0f || to >= 0f ? string.Format(CultureInfo.InvariantCulture, "_{0:0.##}-{1:0.##}", from, to) : "");
        }

        static void RenderSubject(Subject s, float step, bool useGenerated, float from, float to, Json times, StringBuilder log)
        {
            string fullPath = FindModel(s.fullTake);
            if (fullPath == null) throw new Exception("원본 FBX 없음: " + s.fullTake);
            var clip = FullTakeClip(fullPath);
            if (clip == null) throw new Exception("clip 없음: " + fullPath);
            float fps = clip.frameRate > 0 ? clip.frameRate : 30f;

            Scene scene = EditorSceneManager.NewPreviewScene();
            var tempObjects = new List<UnityEngine.Object>();
            RenderTexture rt = null; Texture2D frameTex = null, sheet = null; Mesh tmp = new Mesh();
            try
            {
                // 표시 인스턴스: Generated prefab(원본 텍스처 재질) 우선. clip 경로가 맞지 않으면 원본 FBX 자체.
                GameObject inst = null, target = null; string source;
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(s.prefab);
                if (prefab != null && useGenerated)
                {
                    inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                    var an = inst.GetComponentInChildren<Animator>(true);
                    target = an != null ? an.gameObject : inst;
                    if (BindRatio(clip, target) < 0.9f) { UnityEngine.Object.DestroyImmediate(inst); inst = null; }
                }
                if (inst == null)
                {
                    inst = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(fullPath), scene);
                    target = inst; source = useGenerated ? "sourceRaw(prefab 경로 불일치/없음)" : "sourceRaw(요청)";
                }
                else source = "generatedPrefab";
                inst.transform.position = Vector3.zero; inst.transform.rotation = Quaternion.identity; // 원점 정규화
                foreach (var a in inst.GetComponentsInChildren<Animator>(true)) a.enabled = false;  // 샘플값을 Animator가 덮지 않게
                float bindRatio = BindRatio(clip, target);

                var renderers = inst.GetComponentsInChildren<Renderer>(true).Where(r => !(r is ParticleSystemRenderer)).ToArray();
                var matInfo = new List<string>();
                foreach (var r in renderers)
                {
                    if (r is SkinnedMeshRenderer smr) smr.updateWhenOffscreen = true;
                    var mats = r.sharedMaterials;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        var src = mats[i];
                        Texture tex = src == null ? null : src.HasProperty("_BaseMap") ? src.GetTexture("_BaseMap") : src.HasProperty("_MainTex") ? src.GetTexture("_MainTex") : null;
                        matInfo.Add(r.name + "[" + i + "]=" + (src ? src.name : "null") + " tex=" + (tex ? tex.name : "NONE"));
                        if (UnlitPreview)
                        {
                            var sh = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Texture");
                            var m = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
                            Color c = src != null && src.HasProperty("_BaseColor") ? src.GetColor("_BaseColor") : src != null && src.HasProperty("_Color") ? src.GetColor("_Color") : Color.white;
                            if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex);
                            if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
                            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
                            mats[i] = m; tempObjects.Add(m);
                        }
                    }
                    if (UnlitPreview) r.sharedMaterials = mats; // 인스턴스(Preview Scene)에만 적용, 에셋 불변
                }
                // CPU 베이크 표시: 원본 SkinnedMeshRenderer는 끄고(뼈 유지) 매 샘플 BakeMesh 결과를 임시 MeshRenderer로 그린다.
                var proxies = new List<KeyValuePair<SkinnedMeshRenderer, MeshFilter>>();
                if (BakeSkinnedForRender)
                    foreach (var smr in renderers.OfType<SkinnedMeshRenderer>())
                    {
                        if (smr.sharedMesh == null) continue;
                        var pg = new GameObject("TempBaked_" + smr.name); SceneManager.MoveGameObjectToScene(pg, scene);
                        var mf = pg.AddComponent<MeshFilter>(); var mr = pg.AddComponent<MeshRenderer>();
                        var bm = new Mesh { hideFlags = HideFlags.HideAndDontSave }; tempObjects.Add(bm);
                        mf.sharedMesh = bm; mr.sharedMaterials = smr.sharedMaterials;
                        smr.enabled = false;
                        proxies.Add(new KeyValuePair<SkinnedMeshRenderer, MeshFilter>(smr, mf));
                    }

                if (!UnlitPreview)
                {
                    var lg = new GameObject("TempKeyLight"); SceneManager.MoveGameObjectToScene(lg, scene);
                    var l = lg.AddComponent<Light>(); l.type = LightType.Directional; l.intensity = 1.2f;
                    lg.transform.rotation = Quaternion.Euler(35, -30, 0);
                }

                // 샘플 시각
                float t0 = Mathf.Clamp(from, 0f, clip.length), t1 = to < 0f ? clip.length : Mathf.Clamp(to, t0, clip.length);
                var ts = new List<float>();
                for (float t = t0; t < t1 - 1e-4f; t += step) ts.Add(t);
                ts.Add(t1);

                // 프레이밍: Take 전체(샘플 시각 + 매 원본 프레임) 포즈 합집합, 무기 포함
                Bounds all = new Bounds(); bool has = false; int excludedWeaponFrames = 0;
                int nf = Mathf.RoundToInt(clip.length * fps);
                for (int f = Mathf.FloorToInt(t0 * fps); f <= Mathf.CeilToInt(t1 * fps) && f <= nf; f++)
                {
                    clip.SampleAnimation(target, Mathf.Min(clip.length, f / fps));
                    var b = UnionBounds(renderers.Where(r => !IsWeapon(r)), tmp);
                    if (b.size == Vector3.zero) b = UnionBounds(renderers, tmp);
                    if (!has) { all = b; has = true; } else all.Encapsulate(b);
                    // 무기: 손에 들린 범위만 포함(꼭짓점 단위로 몸 근처만). 멀리 날아간 투사체는 전신 프레이밍을 망치므로 제외하고 기록.
                    float reach = Mathf.Max(b.size.y, 1e-4f) * WeaponFrameReach + b.extents.magnitude;
                    foreach (var w in renderers.Where(IsWeapon))
                    {
                        var wb = UnionBounds(new[] { w }, tmp);
                        for (int c = 0; c < 8; c++)
                        {
                            var pt = wb.center + Vector3.Scale(wb.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                            if (Vector3.Distance(pt, b.center) <= reach) all.Encapsulate(pt); else excludedWeaponFrames++;
                        }
                    }
                }
                float aspect = (float)FrameW / FrameH;
                float ortho = Mathf.Max(all.size.y * 0.5f, all.size.x * 0.5f / aspect) * FrameMargin;
                float dist = all.size.magnitude + 1f;

                var camGo = new GameObject("TempAuditCamera"); SceneManager.MoveGameObjectToScene(camGo, scene);
                var cam = camGo.AddComponent<Camera>();
                cam.enabled = false; cam.scene = scene; cam.orthographic = true; cam.orthographicSize = Mathf.Max(0.01f, ortho);
                cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = Background;
                cam.nearClipPlane = 0.01f; cam.farClipPlane = dist * 2f + all.size.z;
                camGo.transform.position = all.center - Vector3.forward * dist;
                camGo.transform.rotation = Quaternion.LookRotation(Vector3.forward, Vector3.up);
                rt = new RenderTexture(FrameW, FrameH, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4, hideFlags = HideFlags.HideAndDontSave };
                cam.targetTexture = rt;
                frameTex = new Texture2D(FrameW, FrameH, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };

                int cols = Mathf.Min(SheetCols, ts.Count), rows = Mathf.CeilToInt(ts.Count / (float)cols);
                const int header = 40;
                sheet = new Texture2D(cols * FrameW, rows * FrameH + header, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                var fill = Enumerable.Repeat((Color32)Color.black, sheet.width * sheet.height).ToArray(); sheet.SetPixels32(fill);
                string fileName = Path.GetFileName(fullPath);
                DrawText(sheet, 6, sheet.height - 8, $"{s.key} {(source.StartsWith("generated") ? "GEN" : "RAW")} {fileName} CLIP={clip.name} LEN={clip.length:F3}S {nf}F {fps:F0}FPS STEP={step:F2}S", 2, Color.white);

                string sub = Path.Combine(OutDir, "frames_" + s.key);
                if (SaveIndividualFrames) Directory.CreateDirectory(sub);
                times.Obj().Kv("key", s.key).Kv("fbx", fullPath).Kv("clip", clip.name).Kv("length", clip.length).Kv("fps", fps).Kv("frames", nf)
                    .Kv("source", source).Kv("curveBindRatio", bindRatio).Kv("bakedSkinned", proxies.Count).Kv("from", t0).Kv("to", t1)
                    .Kv("framingExcludedWeaponCorners", excludedWeaponFrames).Kv("framingBoundsCenter", V(all.center)).Kv("framingBoundsSize", V(all.size)).Kv("orthoSize", ortho)
                    .Key("materials").Arr(); foreach (var m in matInfo) times.V(m); times.End();
                times.Key("samples").Arr();
                for (int i = 0; i < ts.Count; i++)
                {
                    float t = ts[i]; int frame = Mathf.RoundToInt(t * fps);
                    clip.SampleAnimation(target, t);
                    foreach (var kv in proxies)
                    {
                        kv.Key.BakeMesh(kv.Value.sharedMesh, false); // Builder PM 실측 규칙: 결과에 lossyScale 반영됨 → pos/rot만
                        kv.Value.sharedMesh.RecalculateBounds();
                        kv.Value.transform.SetPositionAndRotation(kv.Key.transform.position, kv.Key.transform.rotation);
                        kv.Value.transform.localScale = Vector3.one;
                    }
                    var prevActive = RenderTexture.active;
                    cam.Render();
                    RenderTexture.active = rt;
                    frameTex.ReadPixels(new Rect(0, 0, FrameW, FrameH), 0, 0);
                    RenderTexture.active = prevActive;
                    DrawBox(frameTex, 0, FrameH - 40, FrameW, 40, new Color(0, 0, 0, 0.75f));
                    DrawText(frameTex, 6, FrameH - 4, $"F{frame:000} T={t:F2}S #{i}", 2, Color.yellow);
                    DrawText(frameTex, 6, FrameH - 22, $"{s.key} {Path.GetFileNameWithoutExtension(fullPath)}", 1, Color.white);
                    frameTex.Apply(false);
                    string file = null;
                    if (SaveIndividualFrames)
                    {
                        file = $"frames_{s.key}/{s.key}_{(source.StartsWith("generated") ? "gen" : "raw")}_F{frame:000}_t{t:F2}.png";
                        if (!WriteBytes(file, frameTex.EncodeToPNG(), log)) { times.End().Kv("aborted", "write failed").End(); return; }
                    }
                    int cx = (i % cols) * FrameW, cy = sheet.height - header - (i / cols + 1) * FrameH;
                    sheet.SetPixels32(cx, cy, FrameW, FrameH, frameTex.GetPixels32());
                    times.Obj().Kv("i", i).Kv("t", t).Kv("frame", frame).Kv("file", file ?? "").Kv("sheetCol", i % cols).Kv("sheetRow", i / cols).End();
                }
                times.End();
                sheet.Apply(false);
                string sheetFile = "sheet_" + Tag(s.key, source.StartsWith("generated"), from, to) + ".png";
                WriteBytes(sheetFile, sheet.EncodeToPNG(), log);
                times.Kv("sheet", sheetFile).End();
                log.AppendLine($"[Render] {s.key}: {ts.Count} samples, source={source}, bind={bindRatio:P0}, bounds={V(all.size)}");
            }
            finally
            {
                if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
                if (frameTex != null) UnityEngine.Object.DestroyImmediate(frameTex);
                if (sheet != null) UnityEngine.Object.DestroyImmediate(sheet);
                UnityEngine.Object.DestroyImmediate(tmp);
                foreach (var o in tempObjects) if (o != null) UnityEngine.Object.DestroyImmediate(o);
                EditorSceneManager.ClosePreviewScene(scene); // 씬 안의 인스턴스/카메라/조명 모두 파괴
            }
        }

        // =====================================================================
        // ProbeHandWeapon: 손 뼈·검 world 좌표를 sourceRaw / generatedPrefab 양쪽에서 매 원본 프레임 대조
        // =====================================================================
        /// <summary>렌더 없이 수치만. 검-손 거리가 raw에서도 벌어지면 원본/커브 문제, gen에서만 벌어지면 prefab 구성 문제,
        /// 둘 다 붙어 있으면 렌더(스키닝 표시) 문제. 거리·좌표는 frame0 전신 높이로 나눈 비율(+원본 단위 world도 기록).</summary>
        /// <summary>전사 대표 검토 묶음: Audit + 전체(.25) gen/raw 베이크 시트 + 접촉 후보 구간 1/30 raw 시트 + 손/검 대조.</summary>
        public static string ExportWarriorReview(float contactFrom = 5.2f, float contactTo = 6.0f)
        {
            var log = new StringBuilder();
            log.AppendLine(Audit("Warrior"));
            log.AppendLine(RenderSamples(0.25f, "Warrior", true, 0f, -1f));
            log.AppendLine(RenderSamples(0.25f, "Warrior", false, 0f, -1f));
            log.AppendLine(RenderSamples(1f / 30f, "Warrior", false, contactFrom, contactTo));
            log.AppendLine(ProbeHandWeapon("Warrior", 4.5f, 6.5f));
            return log.ToString();
        }

        public static string ProbeHandWeapon(string key = "Warrior", float from = 4.5f, float to = 6.5f)
        {
            var log = new StringBuilder();
            if (!EnsureOutDir(log) || !CheckDisk(log)) return log.ToString();
            var s = Subjects.FirstOrDefault(x => x.key == key);
            if (s == null) return "[ERROR] unknown key " + key;
            string fullPath = FindModel(s.fullTake);
            var clip = fullPath != null ? FullTakeClip(fullPath) : null;
            if (clip == null) return "[ERROR] clip 없음 " + s.fullTake;
            var j = new Json();
            j.Obj().Kv("key", key).Kv("fbx", fullPath).Kv("clip", clip.name).Kv("from", from).Kv("to", to)
                .Kv("note", "rel=값/frame0높이. handToWeaponCenter/handToWeaponPivot 거리가 구간 내 일정하면 검이 손에 붙어 움직임").Key("modes").Arr();
            foreach (bool gen in new[] { false, true })
            {
                try { var mj = new Json(); ProbeOne(s, fullPath, clip, gen, from, to, mj, log); j.Raw(mj.ToString()); }
                catch (Exception e) { log.AppendLine("[ERROR] " + (gen ? "gen" : "raw") + ": " + e); }
            }
            j.End().End();
            WriteText("probe_" + key + string.Format(CultureInfo.InvariantCulture, "_{0:0.##}-{1:0.##}.json", from, to), j.ToString(), log);
            return log.ToString();
        }

        static void ProbeOne(Subject s, string fullPath, AnimationClip clip, bool gen, float from, float to, Json j, StringBuilder log)
        {
            Scene scene = EditorSceneManager.NewPreviewScene();
            Mesh tmp = new Mesh();
            try
            {
                GameObject inst, target;
                if (gen)
                {
                    var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(s.prefab);
                    if (prefab == null) { log.AppendLine("[SKIP] gen prefab 없음"); j.Obj().Kv("mode", "gen").Kv("error", "prefab 없음").End(); return; }
                    inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                    var an = inst.GetComponentInChildren<Animator>(true); target = an != null ? an.gameObject : inst;
                }
                else { inst = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(fullPath), scene); target = inst; }
                inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                foreach (var a in inst.GetComponentsInChildren<Animator>(true)) a.enabled = false;

                var all = target.GetComponentsInChildren<Transform>(true);
                Transform handR = all.FirstOrDefault(t => t.name.EndsWith("Hand_R")) ?? all.FirstOrDefault(t => t.name.ToLowerInvariant().Contains("hand") && t.name.EndsWith("R"));
                Transform handL = all.FirstOrDefault(t => t.name.EndsWith("Hand_L"));
                var renderers = inst.GetComponentsInChildren<Renderer>(true).Where(r => !(r is ParticleSystemRenderer)).ToArray();
                var weapons = renderers.Where(IsWeapon).ToArray();
                var body = renderers.Where(r => !IsWeapon(r)).ToArray();
                Transform wpn = weapons.Length > 0 ? weapons[0].transform : null;

                clip.SampleAnimation(target, 0f);
                var b0 = UnionBounds(renderers, tmp); float h = Mathf.Max(1e-5f, b0.size.y);
                j.Obj().Kv("mode", gen ? "generatedPrefab" : "sourceRaw").Kv("bindRatio", BindRatio(clip, target)).Kv("frame0Height", h)
                    .Kv("handR", handR ? AnimationUtility.CalculateTransformPath(handR, target.transform) : "(none)")
                    .Kv("handL", handL ? AnimationUtility.CalculateTransformPath(handL, target.transform) : "(none)")
                    .Kv("weapon", wpn ? AnimationUtility.CalculateTransformPath(wpn, target.transform) + " [" + weapons[0].GetType().Name + "]" : "(none)")
                    .Kv("weaponSkinnedRootBone", weapons.Length > 0 && weapons[0] is SkinnedMeshRenderer ws && ws.rootBone ? ws.rootBone.name : "")
                    .Kv("weaponLossyScale", wpn ? V(wpn.lossyScale) : "").Key("frames").Arr();

                float fps = clip.frameRate > 0 ? clip.frameRate : 30f;
                float dMin = float.MaxValue, dMax = 0f;
                for (int f = Mathf.FloorToInt(from * fps); f <= Mathf.CeilToInt(to * fps); f++)
                {
                    float t = Mathf.Clamp(f / fps, 0f, clip.length);
                    clip.SampleAnimation(target, t);
                    var wb = weapons.Length > 0 ? UnionBounds(weapons, tmp) : new Bounds();
                    var bb = UnionBounds(body, tmp);
                    j.Obj().Kv("f", f).Kv("t", t);
                    if (handR) j.Kv("handR_world", V(handR.position)).Kv("handR_rel", V((handR.position - b0.center) / h));
                    if (handL) j.Kv("handL_rel", V((handL.position - b0.center) / h));
                    if (wpn)
                    {
                        j.Kv("weaponPivot_world", V(wpn.position)).Kv("weaponCenter_world", V(wb.center)).Kv("weaponCenter_rel", V((wb.center - b0.center) / h));
                        if (handR)
                        {
                            float dc = Vector3.Distance(handR.position, wb.center) / h, dp = Vector3.Distance(handR.position, wpn.position) / h;
                            j.Kv("handToWeaponCenter_rel", dc).Kv("handToWeaponPivot_rel", dp);
                            dMin = Mathf.Min(dMin, dc); dMax = Mathf.Max(dMax, dc);
                        }
                    }
                    j.Kv("bodyBakedCenter_rel", V((bb.center - b0.center) / h)).Kv("bodyBakedSize_rel", V(bb.size / h)).End();
                }
                j.End().Kv("handToWeaponCenterMin", dMin).Kv("handToWeaponCenterMax", dMax).End();
                log.AppendLine($"[Probe] {s.key} {(gen ? "gen" : "raw")}: hand={handR?.name} weapon={wpn?.name} hand-weaponCenter rel {dMin:F3}~{dMax:F3}");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tmp);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        // =====================================================================
        // 공통
        // =====================================================================
        static float BindRatio(AnimationClip clip, GameObject target)
        {
            var tb = AnimationUtility.GetCurveBindings(clip).Where(b => b.type == typeof(Transform)).ToArray();
            if (tb.Length == 0) return 0f;
            return tb.Count(b => b.path == "" || target.transform.Find(b.path) != null) / (float)tb.Length;
        }

        static bool IsWeapon(Renderer r)
        {
            string hay = (r.name + " " + string.Join(" ", r.sharedMaterials.Where(m => m).Select(m => m.name))).ToLowerInvariant();
            return WeaponKeywords.Any(w => hay.Contains(w));
        }

        // 현재 포즈 월드 bounds. 스킨드는 BakeMesh(false) + position/rotation(기존 Builder PM 실측 규칙과 동일).
        static Bounds UnionBounds(IEnumerable<Renderer> rs, Mesh tmp)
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

        static Bounds PoseBounds(GameObject go, Mesh tmp) { return UnionBounds(go.GetComponentsInChildren<Renderer>(true).Where(r => !(r is ParticleSystemRenderer)), tmp); }

        // 원본 전체 Take 선택: Importer takeInfo 이름+전체 범위와 일치하는 클립 우선, 없으면 가장 긴 클립.
        // (분리 클립 Warrior_Idle/Attack이 같은 FBX에 추가된 뒤 FirstOrDefault가 분리 클립을 전체 Take로 오인하는 것 방지)
        public static string FullTakeOverride = null; // 명시 선택(클립 이름). null이면 자동
        static AnimationClip FullTakeClip(string path)
        {
            var clips = LoadClips(path);
            if (clips.Count == 0) return null;
            if (!string.IsNullOrEmpty(FullTakeOverride)) { var o = clips.FirstOrDefault(c => c.name == FullTakeOverride); if (o != null) return o; }
            var imp = AssetImporter.GetAtPath(path) as ModelImporter;
            var take = imp != null && imp.importedTakeInfos != null && imp.importedTakeInfos.Length > 0 ? imp.importedTakeInfos[0] : default(TakeInfo);
            if (imp != null && imp.importedTakeInfos != null && imp.importedTakeInfos.Length > 0)
            {
                float takeLen = take.stopTime - take.startTime;
                var match = clips.Where(c => Mathf.Abs(c.length - takeLen) < 0.5f / Mathf.Max(1f, take.sampleRate))
                                 .OrderByDescending(c => c.name == take.defaultClipName || c.name == take.name).FirstOrDefault();
                if (match != null) return match;
            }
            return clips.OrderByDescending(c => c.length).First();
        }

        static List<AnimationClip> LoadClips(string path)
        {
            return AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__")).ToList();
        }

        // 파일명(확장자 제외) 정확 일치, '*'로 끝나면 접두 일치. 한글 경로 정규화 차이를 피하려 AssetDatabase 검색 사용.
        static string FindModel(string name)
        {
            bool prefix = name.EndsWith("*"); string n = name.TrimEnd('*');
            foreach (var g in AssetDatabase.FindAssets(n + " t:Model", new[] { SourceRoot }))
            {
                string p = AssetDatabase.GUIDToAssetPath(g);
                string f = Path.GetFileNameWithoutExtension(p);
                if (prefix ? f.StartsWith(n, StringComparison.Ordinal) : f == n) return p;
            }
            return null;
        }

        static string V(Vector3 v) { return string.Format(CultureInfo.InvariantCulture, "({0:0.#####},{1:0.#####},{2:0.#####})", v.x, v.y, v.z); }

        static bool EnsureOutDir(StringBuilder log)
        {
            try { Directory.CreateDirectory(OutDir); return true; }
            catch (Exception e) { log.AppendLine("[WRITE-FAIL] mkdir " + OutDir + ": " + e.Message); return false; }
        }

        static bool CheckDisk(StringBuilder log)
        {
            try
            {
                var d = new DriveInfo(Path.GetPathRoot(OutDir));
                long mb = d.AvailableFreeSpace / (1024 * 1024);
                if (mb < MinFreeMB) { log.AppendLine($"[ABORT] 디스크 여유 {mb}MB < MinFreeMB {MinFreeMB}MB. 아무것도 쓰지 않음."); return false; }
                return true;
            }
            catch (Exception e) { log.AppendLine("[WARN] 디스크 확인 실패(계속): " + e.Message); return true; }
        }

        static bool WriteText(string rel, string text, StringBuilder log) { return WriteBytes(rel, new UTF8Encoding(false).GetBytes(text), log); }

        static bool WriteBytes(string rel, byte[] data, StringBuilder log)
        {
            string full = Path.Combine(OutDir, rel);
            try { File.WriteAllBytes(full, data); log.AppendLine($"[WROTE] {full} ({data.Length / 1024}KB)"); return true; }
            catch (Exception e) { log.AppendLine($"[WRITE-FAIL] {full}: {e.GetType().Name} {e.Message}"); return false; }
        }

        // ── 최소 JSON 작성기(중첩 배열/본 샘플용; JsonUtility 미사용) ──
        class Json
        {
            readonly StringBuilder sb = new StringBuilder();
            readonly Stack<bool> first = new Stack<bool>();   // 현재 컨테이너에 아직 원소가 없는가
            readonly Stack<char> closers = new Stack<char>();
            bool afterKey;
            void Sep()
            {
                if (afterKey) { afterKey = false; return; }
                if (first.Count > 0) { if (!first.Peek()) sb.Append(','); first.Pop(); first.Push(false); }
            }
            public Json Obj() { Sep(); sb.Append('{'); first.Push(true); closers.Push('}'); return this; }
            public Json Arr() { Sep(); sb.Append('['); first.Push(true); closers.Push(']'); return this; }
            public Json End() { afterKey = false; first.Pop(); sb.Append(closers.Pop()); return this; }
            public Json Raw(string json) { Sep(); sb.Append(json); return this; }
            public Json Key(string k) { Sep(); Str(k); sb.Append(':'); afterKey = true; return this; }
            public Json Kv(string k, string v) { return Key(k).V(v); }
            public Json Kv(string k, float v) { return Key(k).V(v); }
            public Json Kv(string k, long v) { Key(k); afterKey = false; sb.Append(v.ToString(CultureInfo.InvariantCulture)); return this; }
            public Json Kv(string k, int v) { return Kv(k, (long)v); }
            public Json Kv(string k, bool v) { Key(k); afterKey = false; sb.Append(v ? "true" : "false"); return this; }
            public Json V(string v) { Sep(); Str(v); return this; }
            public Json V(float v)
            {
                Sep();
                if (float.IsNaN(v) || float.IsInfinity(v)) sb.Append("null");
                else sb.Append(v.ToString("G6", CultureInfo.InvariantCulture));
                return this;
            }
            void Str(string s)
            {
                sb.Append('"');
                foreach (char c in s ?? "")
                {
                    if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                    else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                }
                sb.Append('"');
            }
            public override string ToString() { return sb.ToString(); }
        }

        // ── 5x7 비트맵 글꼴(영문 대문자/숫자/기호). y는 글자 윗변(텍스처 좌표: 아래가 0) ──
        static Dictionary<char, string[]> glyphs;
        static void DrawText(Texture2D tex, int x, int yTop, string text, int scale, Color color)
        {
            if (glyphs == null) glyphs = BuildGlyphs();
            int cx = x;
            foreach (char raw in text.ToUpperInvariant())
            {
                if (!glyphs.TryGetValue(raw, out var g)) g = glyphs['?'];
                for (int row = 0; row < 7; row++)
                    for (int col = 0; col < 5; col++)
                        if (g[row][col] == '#')
                            for (int sy = 0; sy < scale; sy++)
                                for (int sx = 0; sx < scale; sx++)
                                {
                                    int px = cx + col * scale + sx, py = yTop - row * scale - sy;
                                    if (px >= 0 && py >= 0 && px < tex.width && py < tex.height) tex.SetPixel(px, py, color);
                                }
                cx += 6 * scale;
                if (cx > tex.width - 6 * scale) break;
            }
        }

        static void DrawBox(Texture2D tex, int x, int y, int w, int h, Color c)
        {
            for (int py = Mathf.Max(0, y); py < Mathf.Min(tex.height, y + h); py++)
                for (int px = Mathf.Max(0, x); px < Mathf.Min(tex.width, x + w); px++)
                    tex.SetPixel(px, py, Color.Lerp(tex.GetPixel(px, py), new Color(c.r, c.g, c.b, 1f), c.a));
        }

        static Dictionary<char, string[]> BuildGlyphs()
        {
            string src = @"
0| ### |#   #|#  ##|# # #|##  #|#   #| ###
1|  #  | ##  |  #  |  #  |  #  |  #  | ###
2| ### |#   #|    #|   # |  #  | #   |#####
3|#####|   # |  #  |   # |    #|#   #| ###
4|   # |  ## | # # |#  # |#####|   # |   #
5|#####|#    |#### |    #|    #|#   #| ###
6|  ## | #   |#    |#### |#   #|#   #| ###
7|#####|    #|   # |  #  | #   | #   | #
8| ### |#   #|#   #| ### |#   #|#   #| ###
9| ### |#   #|#   #| ####|    #|   # | ##
A| ### |#   #|#   #|#####|#   #|#   #|#   #
B|#### |#   #|#   #|#### |#   #|#   #|####
C| ### |#   #|#    |#    |#    |#   #| ###
D|#### |#   #|#   #|#   #|#   #|#   #|####
E|#####|#    |#    |#### |#    |#    |#####
F|#####|#    |#    |#### |#    |#    |#
G| ### |#   #|#    |# ###|#   #|#   #| ####
H|#   #|#   #|#   #|#####|#   #|#   #|#   #
I| ### |  #  |  #  |  #  |  #  |  #  | ###
J|  ###|   # |   # |   # |   # |#  # | ##
K|#   #|#  # |# #  |##   |# #  |#  # |#   #
L|#    |#    |#    |#    |#    |#    |#####
M|#   #|## ##|# # #|# # #|#   #|#   #|#   #
N|#   #|#   #|##  #|# # #|#  ##|#   #|#   #
O| ### |#   #|#   #|#   #|#   #|#   #| ###
P|#### |#   #|#   #|#### |#    |#    |#
Q| ### |#   #|#   #|#   #|# # #|#  # | ## #
R|#### |#   #|#   #|#### |# #  |#  # |#   #
S| ####|#    |#    | ### |    #|    #|####
T|#####|  #  |  #  |  #  |  #  |  #  |  #
U|#   #|#   #|#   #|#   #|#   #|#   #| ###
V|#   #|#   #|#   #|#   #|#   #| # # |  #
W|#   #|#   #|#   #|# # #|# # #|# # #| # #
X|#   #|#   #| # # |  #  | # # |#   #|#   #
Y|#   #|#   #| # # |  #  |  #  |  #  |  #
Z|#####|    #|   # |  #  | #   |#    |#####
.|     |     |     |     |     | ##  | ##
_|     |     |     |     |     |     |#####
-|     |     |     |#####|     |     |
=|     |     |#####|     |#####|     |
:|     | ##  | ##  |     | ##  | ##  |
/|    #|    #|   # |  #  | #   |#    |#
(|   # |  #  | #   | #   | #   |  #  |   #
)| #   |  #  |   # |   # |   # |  #  | #
+|     |  #  |  #  |#####|  #  |  #  |
#| # # |#####| # # | # # | # # |#####| # #
?| ### |#   #|    #|   # |  #  |     |  #
 |     |     |     |     |     |     |     ";
            var d = new Dictionary<char, string[]>();
            foreach (var line in src.Split('\n'))
            {
                if (line.Length < 2 || line[1] != '|') continue;
                var parts = line.Substring(2).Split('|');
                if (parts.Length < 7) continue;
                d[line[0]] = parts.Take(7).Select(p => p.PadRight(5).Substring(0, 5)).ToArray();
            }
            return d;
        }
    }
}
#endif
