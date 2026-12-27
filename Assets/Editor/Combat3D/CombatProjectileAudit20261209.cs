// 2026-12-09 원본 발사체(궁수 Arrow 등) 감사 (combat-animation 소유, 실행은 PM만). 읽기 전용.
// 원본 FBX 인스턴스(Preview Scene)에 전체 Take를 매 프레임 샘플해 발사체 메시의 위치/가시성/손·활 거리와
// 발사체 관련 커브(위치·회전·스케일·활성/렌더러 enabled)를 기록한다. 커브/Importer/에셋은 변경하지 않는다.
//
// PM 호출: Combat3D.EditorTools.CombatProjectileAudit20261209.ProbeProjectile();               // Archer, "arrow"
//          Combat3D.EditorTools.CombatProjectileAudit20261209.ProbeProjectile("Magicion", "staff"); // 비교용(발사체 아님 확인)
// 출력: docs/handoff/AnimationReviewEvidence_20261209/Audit20261209/projectile_<fbx>.json (수십 KB)
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Combat3D.EditorTools
{
    public static class CombatProjectileAudit20261209
    {
        public static float LaunchRel = 0.15f;   // 손에서 (높이×값) 넘게 멀어지기 시작하면 발사 후보
        public static float StopSpeedRel = 0.05f;// 초당 (높이×값) 미만으로 느려지면 정지/도달 후보

        [Serializable] public class CurveInfo { public string path, prop, type; public int keys; public float v0, min, max, firstChangeTime, lastChangeTime; }
        [Serializable] public class FrameInfo { public int f; public float t; public bool visible; public float lossyScale, distHandRel, distBowRel, distBodyCenterRel, speedRel; public string centerRel; }
        [Serializable] public class Report
        {
            public string fbx, clip, keyword, generated, note;
            public float length, fps, bodyHeight;
            public List<string> projectileRenderers = new List<string>();
            public List<string> projectileParentChains = new List<string>();
            public string hand, bow;
            public List<CurveInfo> curves = new List<CurveInfo>();
            public List<FrameInfo> frames = new List<FrameInfo>();
            public int launchFrameCandidate = -1, arrivalFrameCandidate = -1, maxDistanceFrame = -1, returnToHandFrame = -1;
            public List<string> visibilityChanges = new List<string>();
            public List<string> summary = new List<string>();
        }

        /// <summary>fbxName: 확장자 없는 원본 파일명(예 "Archor"). keyword: 발사체 렌더러/재질 이름 부분 문자열.</summary>
        public static string ProbeProjectile(string fbxName = "Archor", string keyword = "arrow")
        {
            string path = AssetDatabase.FindAssets(fbxName + " t:Model", new[] { "Assets/Art/Combat3D/Source" })
                .Select(AssetDatabase.GUIDToAssetPath).FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == fbxName);
            if (path == null) return "[ERROR] FBX 없음 " + fbxName;
            var clip = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
                .Where(c => !c.name.StartsWith("__preview__")).OrderByDescending(c => c.length).FirstOrDefault(); // 전체 Take(가장 긴 클립)
            if (clip == null) return "[ERROR] clip 없음 " + path;
            var rep = new Report { fbx = path, clip = clip.name, keyword = keyword, generated = DateTime.Now.ToString("s"), length = clip.length, fps = clip.frameRate > 0 ? clip.frameRate : 30f,
                note = "rel=값/frame0 몸(발사체 제외) 높이. 원본 좌표계(yaw 미적용). 후보 프레임은 자동 판정 — 시트로 확인." };

            Scene scene = EditorSceneManager.NewPreviewScene();
            Mesh tmp = new Mesh();
            try
            {
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path), scene);
                inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                foreach (var a in inst.GetComponentsInChildren<Animator>(true)) a.enabled = false;
                var all = inst.GetComponentsInChildren<Renderer>(true).Where(r => !(r is ParticleSystemRenderer)).ToArray();
                string kw = keyword.ToLowerInvariant();
                Func<Renderer, bool> isProj = r => (r.name + " " + string.Join(" ", r.sharedMaterials.Where(m => m).Select(m => m.name))).ToLowerInvariant().Contains(kw)
                                                   && !r.name.ToLowerInvariant().Contains("bow");
                var proj = all.Where(isProj).ToArray();
                var body = all.Where(r => !isProj(r) && !r.name.ToLowerInvariant().Contains("bow")).ToArray();
                var bow = all.FirstOrDefault(r => r.name.ToLowerInvariant().Contains("bow") && !r.name.ToLowerInvariant().Contains("string"));
                var bones = inst.GetComponentsInChildren<Transform>(true);
                var hands = bones.Where(t => t.name.IndexOf("hand", StringComparison.OrdinalIgnoreCase) >= 0 && t.name.IndexOf("finger", StringComparison.OrdinalIgnoreCase) < 0).ToArray();
                rep.bow = bow ? bow.name : "(none)";
                rep.hand = string.Join(",", hands.Select(x => x.name));
                foreach (var r in proj)
                {
                    rep.projectileRenderers.Add(r.name + " [" + r.GetType().Name + "]");
                    string chain = ""; for (var p = r.transform; p != null && p != inst.transform; p = p.parent) chain = p.name + (chain.Length > 0 ? "/" : "") + chain;
                    rep.projectileParentChains.Add(chain);
                }
                if (proj.Length == 0) { rep.summary.Add("발사체 렌더러 없음(keyword=" + keyword + ")"); return Save(rep); }

                // 발사체 관련 커브: 발사체 transform 자신 또는 조상/자손 경로 + 활성/enabled/scale
                var projPaths = new HashSet<string>(proj.SelectMany(r => r.GetComponentsInParent<Transform>(true).Concat(r.GetComponentsInChildren<Transform>(true)))
                    .Where(t => t != inst.transform).Select(t => AnimationUtility.CalculateTransformPath(t, inst.transform)));
                int n = Mathf.RoundToInt(clip.length * rep.fps);
                foreach (var b in AnimationUtility.GetCurveBindings(clip))
                {
                    bool related = projPaths.Contains(b.path) && (b.path.ToLowerInvariant().Contains(kw) || b.propertyName.Contains("IsActive") || b.propertyName.Contains("Enabled") || b.propertyName.Contains("Scale"));
                    if (!related && !b.path.ToLowerInvariant().Contains(kw)) continue;
                    var c = AnimationUtility.GetEditorCurve(clip, b); if (c == null) continue;
                    var ci = new CurveInfo { path = b.path, prop = b.propertyName, type = b.type.Name, keys = c.length, v0 = c.Evaluate(0), min = float.MaxValue, max = float.MinValue, firstChangeTime = -1, lastChangeTime = -1 };
                    float prev = ci.v0;
                    for (int f = 0; f <= n; f++)
                    {
                        float t = Mathf.Min(clip.length, f / rep.fps), v = c.Evaluate(t);
                        ci.min = Mathf.Min(ci.min, v); ci.max = Mathf.Max(ci.max, v);
                        if (Mathf.Abs(v - prev) > 1e-5f) { if (ci.firstChangeTime < 0) ci.firstChangeTime = t; ci.lastChangeTime = t; }
                        prev = v;
                    }
                    rep.curves.Add(ci);
                }

                clip.SampleAnimation(inst, 0f);
                var b0 = Union(body, tmp); float h = Mathf.Max(1e-5f, b0.size.y); rep.bodyHeight = h;
                Vector3 last = Vector3.zero; bool lastVis = true;
                float maxD = -1;
                for (int f = 0; f <= n; f++)
                {
                    float t = Mathf.Min(clip.length, f / rep.fps);
                    clip.SampleAnimation(inst, t);
                    bool vis = proj.Any(r => r.enabled && r.gameObject.activeInHierarchy);
                    var pb = Union(proj, tmp);
                    float dHand = hands.Length > 0 ? hands.Min(hh => Vector3.Distance(hh.position, pb.center)) / h : -1;
                    float dBow = bow ? Vector3.Distance(Union(new[] { bow }, tmp).center, pb.center) / h : -1;
                    float speed = f == 0 ? 0 : Vector3.Distance(last, pb.center) * rep.fps / h;
                    var fi = new FrameInfo { f = f, t = t, visible = vis, lossyScale = proj[0].transform.lossyScale.magnitude, distHandRel = dHand, distBowRel = dBow,
                        distBodyCenterRel = Vector3.Distance(pb.center, b0.center) / h, speedRel = speed, centerRel = ((pb.center - b0.center) / h).ToString("F3") };
                    rep.frames.Add(fi);
                    if (f > 0 && vis != lastVis) rep.visibilityChanges.Add($"f{f} {(vis ? "보임" : "숨김")}");
                    if (fi.distBodyCenterRel > maxD) { maxD = fi.distBodyCenterRel; rep.maxDistanceFrame = f; }
                    last = pb.center; lastVis = vis;
                }
                // 자동 후보: 손에서 LaunchRel 넘게 멀어지기 시작한 첫 프레임 → 이후 정지(속도 미만) 또는 최대 거리 → 손 근처 재등장
                var fr = rep.frames;
                for (int i = 1; i < fr.Count; i++)
                    if (fr[i].distHandRel > LaunchRel && fr[i - 1].distHandRel <= LaunchRel && fr[i].speedRel > StopSpeedRel) { rep.launchFrameCandidate = fr[i - 1].f; break; }
                if (rep.launchFrameCandidate >= 0)
                {
                    for (int i = rep.launchFrameCandidate + 2; i < fr.Count; i++)
                        if (fr[i].speedRel < StopSpeedRel && fr[i].distHandRel > LaunchRel) { rep.arrivalFrameCandidate = fr[i].f; break; }
                    for (int i = Mathf.Max(rep.launchFrameCandidate + 1, rep.maxDistanceFrame); i < fr.Count; i++)
                        if (fr[i].distHandRel <= LaunchRel) { rep.returnToHandFrame = fr[i].f; break; }
                }
                rep.summary.Add($"발사 후보 f{rep.launchFrameCandidate}, 정지/도달 후보 f{rep.arrivalFrameCandidate}, 최대거리 f{rep.maxDistanceFrame}({maxD:F2}h), 손 복귀 f{rep.returnToHandFrame}");
                rep.summary.Add(rep.visibilityChanges.Count == 0 ? "가시성 변화 없음: 원본 화살은 전 구간 보임(날아간 뒤에도 남음/돌아옴 확인 필요)" : "가시성 변화: " + string.Join(", ", rep.visibilityChanges));
                rep.summary.Add("발사체 관련 커브 " + rep.curves.Count + "개 (삭제/수정하지 않음)");
            }
            catch (Exception e) { rep.summary.Add("[ERROR] " + e); }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tmp);
                EditorSceneManager.ClosePreviewScene(scene);
            }
            return Save(rep);
        }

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
                    m = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one); // Builder PM 실측 규칙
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

        static string Save(Report rep)
        {
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "../docs/handoff/AnimationReviewEvidence_20261209/Audit20261209"));
            string file = Path.Combine(dir, "projectile_" + Path.GetFileNameWithoutExtension(rep.fbx) + "_" + rep.keyword + ".json");
            string status;
            try
            {
                Directory.CreateDirectory(dir);
                if (new DriveInfo(Path.GetPathRoot(dir)).AvailableFreeSpace < 200L * 1024 * 1024) status = "(디스크 부족: 저장 안 함)";
                else { File.WriteAllText(file, JsonUtility.ToJson(rep, true), new UTF8Encoding(false)); status = "→ " + file; }
            }
            catch (Exception e) { status = "[WRITE-FAIL] " + file + ": " + e.Message; }
            return $"[Projectile] {rep.fbx} {rep.clip} renderers=[{string.Join(",", rep.projectileRenderers)}] {status}\n  " + string.Join("\n  ", rep.summary);
        }
    }
}
#endif
