// 무대 자산 담당 도구 (stage-assets). PM이 Unity Editor에서 실행한다.
//  - StageAssetSetup.Audit() : 읽기 전용. 에셋을 수정/저장/재임포트하지 않고 로그+문자열로 보고한다.
//  - StageAssetSetup.Build() : Assets/Art/Combat3D/Generated/Stage/ 아래에 재질/텍스처/Stage.prefab 생성.
// 패키지/렌더 파이프라인은 변경하지 않는다 (URP Lit 사용, 프로젝트 PC_RPAsset 기준).
// 규칙: Roughness를 Smoothness에 직결하지 않는다 (Build가 1-roughness로 명시 변환한 텍스처를 만든다).
//       OP 텍스처는 의미 미확정 → 어떤 슬롯에도 연결하지 않고 투명 처리도 하지 않는다.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class StageAssetSetup
{
    const string SourceRoot = "Assets/Art/Combat3D/Source/배경";
    const string GenRoot = "Assets/Art/Combat3D/Generated/Stage";
    const string GenMat = GenRoot + "/Materials";
    const string GenTex = GenRoot + "/Textures";
    const string PrefabPath = GenRoot + "/Stage.prefab";

    // 텍스처 역할 (파일명 기반 분류. 의미 추측은 하지 않고 이름 그대로 기록)
    enum Role { BaseColor, Normal, Metallic, Roughness, AO, OP, Unknown }

    static Role Classify(string fileName)
    {
        var n = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant().Replace("_", " ");
        if (n.Contains("base color") || n.Contains("basecolor")) return Role.BaseColor;
        if (n.Contains("normal")) return Role.Normal;
        if (n.Contains("metallic")) return Role.Metallic;
        if (n.Contains("roughness")) return Role.Roughness;
        if (n.EndsWith(" ao")) return Role.AO;
        if (n.EndsWith(" op")) return Role.OP;
        return Role.Unknown;
    }

    static List<string> FindFbx() =>
        AssetDatabase.FindAssets("t:Model", new[] { SourceRoot })
            .Select(AssetDatabase.GUIDToAssetPath)
            .Where(p => p.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.Ordinal).ToList();

    // FBX와 같은 폴더의 텍스처 (SM Prop Stage 루트 폴더의 Hood/Money/Monster는 텍스처 없음)
    static Dictionary<Role, List<string>> TexturesFor(string fbxPath)
    {
        var dir = Path.GetDirectoryName(fbxPath).Replace('\\', '/');
        var map = new Dictionary<Role, List<string>>();
        foreach (var f in Directory.GetFiles(dir, "*.png").Concat(Directory.GetFiles(dir, "*.jpg")))
        {
            var p = f.Replace('\\', '/');
            var r = Classify(p);
            if (!map.ContainsKey(r)) map[r] = new List<string>();
            map[r].Add(p);
        }
        foreach (var l in map.Values) l.Sort(StringComparer.Ordinal);
        return map;
    }

    // ───────────────────────── Audit (read-only) ─────────────────────────
    [MenuItem("Tools/Combat3D/Stage/Audit (read-only)")]
    public static void AuditMenu() => Audit();

    public static string Audit()
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== StageAssetSetup.Audit (read-only) ===");
        sb.AppendLine($"RenderPipeline: {(UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline != null ? UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline.name : "(none/Built-in)")}");
        AuditAlembic(sb);

        var fbxs = FindFbx();
        sb.AppendLine($"FBX count: {fbxs.Count} (expect ~10)");
        foreach (var path in fbxs) AuditFbx(sb, path);

        var s = sb.ToString();
        Debug.Log(s);
        return s;
    }

    static void AuditAlembic(StringBuilder sb)
    {
        var manifest = Path.GetFullPath("Packages/manifest.json");
        bool inManifest = File.Exists(manifest) && File.ReadAllText(manifest).Contains("com.unity.formats.alembic");
        bool asm = AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name.Contains("Alembic"));
        sb.AppendLine($"[Alembic] manifest has com.unity.formats.alembic: {inManifest}; Alembic assembly loaded: {asm}");
        foreach (var p in AssetDatabase.FindAssets("", new[] { SourceRoot }).Select(AssetDatabase.GUIDToAssetPath)
                     .Where(x => x.EndsWith(".abc", StringComparison.OrdinalIgnoreCase)))
        {
            var main = AssetDatabase.LoadMainAssetAtPath(p);
            var imp = AssetImporter.GetAtPath(p);
            sb.AppendLine($"  {p}: mainAsset={(main != null ? main.GetType().Name : "null")}, importer={(imp != null ? imp.GetType().Name : "null")}");
        }
        if (!inManifest && !asm)
            sb.AppendLine("  => .abc 미지원: 커튼 애니메이션 '미검증'. 패키지 추가 금지이므로 정적 대안 사용(Stage FBX 내 커튼 메시 또는 Build가 만드는 정적 대체). 재생/형상 일치는 확인 불가.");
    }

    static void AuditFbx(StringBuilder sb, string path)
    {
        sb.AppendLine();
        sb.AppendLine($"--- {path}");
        var imp = AssetImporter.GetAtPath(path) as ModelImporter;
        var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (go == null) { sb.AppendLine("  [FAIL] 로드 실패 (아직 임포트 안 됨?)"); return; }
        if (imp != null)
            sb.AppendLine($"  importer: globalScale={imp.globalScale}, useFileScale={imp.useFileScale}, fileScale={imp.fileScale}, materialImportMode={imp.materialImportMode}, importNormals={imp.importNormals}, animationType={imp.animationType}");

        var mfs = go.GetComponentsInChildren<MeshFilter>(true);
        var smrs = go.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var rends = go.GetComponentsInChildren<Renderer>(true);
        long tris = 0, verts = 0;
        foreach (var m in mfs.Select(x => x.sharedMesh).Where(x => x != null)) { tris += m.triangles.Length / 3; verts += m.vertexCount; }
        foreach (var m in smrs.Select(x => x.sharedMesh).Where(x => x != null)) { tris += m.triangles.Length / 3; verts += m.vertexCount; }
        Bounds b = default; bool first = true;
        foreach (var r in rends) { if (first) { b = r.bounds; first = false; } else b.Encapsulate(r.bounds); }
        sb.AppendLine($"  meshes={mfs.Length}+skinned {smrs.Length}, tris={tris}, verts={verts}, bounds size={b.size.ToString("F2")} center={b.center.ToString("F2")} min.y={b.min.y:F2}");
        var uv = mfs.Select(x => x.sharedMesh).Where(x => x != null).Select(m => m.uv.Length > 0).DefaultIfEmpty(true);
        if (uv.Any(x => !x)) sb.AppendLine("  [WARN] UV 없는 메시 존재");

        // FBX 내장 재질 (임포트가 만든 것)
        var mats = rends.SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct().ToList();
        sb.AppendLine($"  embedded materials ({mats.Count}): " + string.Join(", ", mats.Select(m => m.name + "[" + (m.shader != null ? m.shader.name : "null") + "]")));
        int slots = rends.Sum(r => r.sharedMaterials.Length);
        sb.AppendLine($"  material slots total={slots}");

        // 텍스처 검사표
        var tex = TexturesFor(path);
        foreach (Role role in Enum.GetValues(typeof(Role)))
        {
            if (!tex.TryGetValue(role, out var list)) { if (role != Role.Unknown) sb.AppendLine($"  {role,-10}: (없음)"); continue; }
            foreach (var t in list)
            {
                var ti = AssetImporter.GetAtPath(t) as TextureImporter;
                var t2 = AssetDatabase.LoadAssetAtPath<Texture2D>(t);
                string info = ti == null ? "importer null" :
                    $"type={ti.textureType}, sRGB={ti.sRGBTexture}, alphaSource={ti.alphaSource}, alphaIsTransparency={ti.alphaIsTransparency}, maxSize={ti.maxTextureSize}";
                string size = t2 != null ? $"{t2.width}x{t2.height}" : "?";
                string note = "";
                if (role == Role.Normal && ti != null && ti.textureType != TextureImporterType.NormalMap) note = "  [FIX] Normal이 NormalMap 타입 아님 (Build가 설정)";
                if (role == Role.OP) note = "  [의미 미확정] 연결/투명 처리 안 함";
                if (role == Role.Roughness) note = "  [주의] smoothness=1-roughness 변환 필요, 직결 금지";
                if ((role == Role.Metallic || role == Role.AO || role == Role.Roughness) && ti != null && ti.sRGBTexture) note += "  [주의] 데이터 맵인데 sRGB 켜짐";
                sb.AppendLine($"  {role,-10}: {Path.GetFileName(t)} {size} {info}{note}");
                if (role == Role.OP) AnalyzeOp(sb, t);
            }
        }
        if (tex.Count == 0) sb.AppendLine("  [참고] 같은 폴더에 텍스처 없음 → 재질 판정 불가(Build는 중립 재질 사용)");
        if (tex.TryGetValue(Role.Metallic, out _) != tex.ContainsKey(Role.Roughness)) sb.AppendLine("  [WARN] Metallic/Roughness 한쪽만 존재");
    }

    // OP는 의미를 추측하지 않고 통계만 기록 (파일 바이트를 직접 읽어 임포트 설정을 건드리지 않음)
    static void AnalyzeOp(StringBuilder sb, string assetPath)
    {
        try
        {
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            if (!ImageConversion.LoadImage(tex, File.ReadAllBytes(assetPath))) { sb.AppendLine("      OP 통계: 디코드 실패"); return; }
            var px = tex.GetPixels32();
            int step = Mathf.Max(1, px.Length / 65536);
            float r = 0, g = 0, bl = 0, a = 0; int n = 0; byte minA = 255, maxA = 0;
            for (int i = 0; i < px.Length; i += step) { r += px[i].r; g += px[i].g; bl += px[i].b; a += px[i].a; n++; minA = (byte)Mathf.Min(minA, px[i].a); maxA = (byte)Mathf.Max(maxA, px[i].a); }
            sb.AppendLine($"      OP 통계(샘플 {n}): meanRGBA=({r / n:F0},{g / n:F0},{bl / n:F0},{a / n:F0}), alpha 범위 {minA}-{maxA}. 의미는 PM/제작자 확인 전까지 미확정.");
            UnityEngine.Object.DestroyImmediate(tex);
        }
        catch (Exception e) { sb.AppendLine("      OP 통계 실패: " + e.Message); }
    }

    // ───────────────────────── Build ─────────────────────────
    [MenuItem("Tools/Combat3D/Stage/Build Stage.prefab")]
    public static void BuildMenu() => Build();

    public static void Build()
    {
        EnsureFolder(GenRoot); EnsureFolder(GenMat); EnsureFolder(GenTex);
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) { Debug.LogError("[StageAssetSetup] URP Lit 셰이더 없음 — 중단 (파이프라인은 변경하지 않는다)"); return; }

        var report = new StringBuilder("=== StageAssetSetup.Build ===\n");
        var root = new GameObject("Stage");
        var variants = new GameObject("Variants"); variants.transform.SetParent(root.transform, false);
        var props = new GameObject("Props"); props.transform.SetParent(root.transform, false);

        try
        {
            foreach (var path in FindFbx())
            {
                var name = Path.GetFileNameWithoutExtension(path);
                var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (fbx == null) { report.AppendLine($"[SKIP] {name}: 로드 실패"); continue; }

                var tex = TexturesFor(path);
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(fbx);
                bool isStage = name.StartsWith("SM Prop Stage");
                inst.transform.SetParent(isStage ? variants.transform : props.transform, false);
                // 레이아웃/활성 변형은 PM이 정한다: Stage1만 기본 활성, 나머지는 비활성 (겹침 방지)
                inst.SetActive(name == "SM Prop Stage1");

                var renderers = inst.GetComponentsInChildren<Renderer>(true);
                var matCache = new Dictionary<string, Material>();
                foreach (var r in renderers)
                {
                    var src = r.sharedMaterials;
                    var dst = new Material[src.Length];
                    for (int i = 0; i < src.Length; i++)
                    {
                        string slotName = src[i] != null ? src[i].name : "slot" + i;
                        string key = name + "|" + slotName;
                        if (!matCache.TryGetValue(key, out var m))
                        {
                            m = MakeMaterial(shader, name, slotName, i, src.Length, tex, report);
                            matCache[key] = m;
                        }
                        dst[i] = m;
                    }
                    r.sharedMaterials = dst; // 인스턴스(프리팹 오버라이드)에만 적용, FBX 임포트 설정은 변경하지 않는다
                }
                report.AppendLine($"[OK] {name}: renderers={renderers.Length}, active={inst.activeSelf}");
            }

            AssetDatabase.SaveAssets();
            PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
            report.AppendLine($"Saved {PrefabPath}");
            report.AppendLine("[참고] .abc 커튼은 Alembic 패키지 부재로 미포함(미검증). 변형 배치/조명/카메라는 PM 결정.");
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }

        AssetDatabase.Refresh();
        Debug.Log(report.ToString());
    }

    static Material MakeMaterial(Shader shader, string fbxName, string slotName, int slotIndex, int slotCount,
        Dictionary<Role, List<string>> tex, StringBuilder report)
    {
        string safe = (fbxName + "_" + slotName).Replace(' ', '_');
        string matPath = $"{GenMat}/{safe}.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (mat == null) { mat = new Material(shader); AssetDatabase.CreateAsset(mat, matPath); }
        mat.shader = shader;

        // BaseColor 선택: 1개면 그것. 여러 개(Stage3: BaseColor1/2)면 슬롯 이름 끝 숫자로 매칭, 못 하면 첫 번째 + 경고
        string base1 = Pick(tex, Role.BaseColor, slotName, slotIndex, report, fbxName);
        if (base1 != null)
        {
            var t = AssetDatabase.LoadAssetAtPath<Texture2D>(base1);
            mat.SetTexture("_BaseMap", t); mat.SetColor("_BaseColor", Color.white);
        }
        else
        {
            mat.SetColor("_BaseColor", new Color(0.5f, 0.5f, 0.5f)); // 텍스처 없는 FBX: 중립 회색 (판정 불가 표기)
            report.AppendLine($"  [{fbxName}/{slotName}] BaseColor 텍스처 없음 → 중립 회색");
        }

        // Normal: 같은 폴더의 Normal. 임포트 타입을 NormalMap으로 보정(원본 PNG 파일 자체는 불변, .meta만 변경)
        if (tex.TryGetValue(Role.Normal, out var nl) && nl.Count > 0)
        {
            SetImporter(nl[0], ti => { ti.textureType = TextureImporterType.NormalMap; });
            mat.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(nl[0]));
            mat.SetFloat("_BumpScale", 1f);
            mat.EnableKeyword("_NORMALMAP");
        }

        // Metallic/Smoothness: Lit은 Metallic=R, Smoothness=A 한 장. smoothness = 1 - roughness 로 명시 변환해 생성
        tex.TryGetValue(Role.Metallic, out var ml); tex.TryGetValue(Role.Roughness, out var rl);
        if (ml != null && rl != null)
        {
            var packed = PackMetalSmooth(ml[0], rl[0], $"{GenTex}/{fbxName.Replace(' ', '_')}_MetalSmooth.png");
            if (packed != null)
            {
                mat.SetTexture("_MetallicGlossMap", packed);
                mat.SetFloat("_Metallic", 1f);
                mat.SetFloat("_Smoothness", 1f);
                mat.SetFloat("_SmoothnessTextureChannel", 0); // 0 = Metallic alpha
                mat.EnableKeyword("_METALLICSPECGLOSSMAP");
                report.AppendLine($"  [{fbxName}] MetalSmooth 생성: R=metallic, A=1-roughness");
            }
        }
        else if (ml != null || rl != null)
            report.AppendLine($"  [{fbxName}] Metallic/Roughness 한쪽만 있음 → 연결 생략");

        // AO (Lit 은 G채널 사용; 그레이스케일 가정 — 컬러 AO면 이후 확인 필요)
        if (tex.TryGetValue(Role.AO, out var al) && al.Count > 0)
        {
            SetImporter(al[0], ti => { ti.sRGBTexture = false; });
            mat.SetTexture("_OcclusionMap", AssetDatabase.LoadAssetAtPath<Texture2D>(al[0]));
            mat.SetFloat("_OcclusionStrength", 1f);
            mat.EnableKeyword("_OCCLUSIONMAP");
        }

        // OP: 의미 미확정 → 연결하지 않는다. 불투명(Opaque) 유지, alpha clip/투명 추측 금지.
        if (tex.ContainsKey(Role.OP)) report.AppendLine($"  [{fbxName}] OP 텍스처 존재: 미연결(의미 미확정), 재질은 Opaque 유지");

        EditorUtility.SetDirty(mat);
        return mat;
    }

    static string Pick(Dictionary<Role, List<string>> tex, Role role, string slotName, int slotIndex, StringBuilder report, string fbxName)
    {
        if (!tex.TryGetValue(role, out var list) || list.Count == 0) return null;
        if (list.Count == 1) return list[0];
        char last = slotName.LastOrDefault(char.IsDigit);
        if (last != default)
        {
            var m = list.FirstOrDefault(p => Path.GetFileNameWithoutExtension(p).EndsWith(last.ToString()));
            if (m != null) return m;
        }
        report.AppendLine($"  [{fbxName}/{slotName}] BaseColor 후보 {list.Count}개, 슬롯 매칭 불가 → 첫 번째 사용(미검증): {Path.GetFileName(list[0])}");
        return list[0];
    }

    static void SetImporter(string path, Action<TextureImporter> change)
    {
        var ti = AssetImporter.GetAtPath(path) as TextureImporter;
        if (ti == null) return;
        var before = (ti.textureType, ti.sRGBTexture);
        change(ti);
        if (before != (ti.textureType, ti.sRGBTexture)) ti.SaveAndReimport();
    }

    // 파일 바이트를 직접 디코드(임포트 Read/Write 설정 불필요). Roughness→Smoothness 는 1-r 로 명시 변환.
    static Texture2D PackMetalSmooth(string metalPath, string roughPath, string outAssetPath)
    {
        var metal = Decode(metalPath); var rough = Decode(roughPath);
        if (metal == null || rough == null) return null;
        int w = Mathf.Max(metal.width, rough.width), h = Mathf.Max(metal.height, rough.height);
        var outTex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
        var px = new Color[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w, v = (y + 0.5f) / h;
                float m = metal.GetPixelBilinear(u, v).r;
                float r = rough.GetPixelBilinear(u, v).r;
                px[y * w + x] = new Color(m, 0f, 0f, 1f - r);
            }
        outTex.SetPixels(px); outTex.Apply();
        File.WriteAllBytes(Path.GetFullPath(outAssetPath), outTex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(outTex); UnityEngine.Object.DestroyImmediate(metal); UnityEngine.Object.DestroyImmediate(rough);
        AssetDatabase.ImportAsset(outAssetPath);
        var ti = AssetImporter.GetAtPath(outAssetPath) as TextureImporter;
        if (ti != null)
        {
            ti.sRGBTexture = false; ti.alphaSource = TextureImporterAlphaSource.FromInput; ti.alphaIsTransparency = false;
            ti.SaveAndReimport();
        }
        return AssetDatabase.LoadAssetAtPath<Texture2D>(outAssetPath);
    }

    static Texture2D Decode(string assetPath)
    {
        var t = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
        t.wrapMode = TextureWrapMode.Repeat;
        return ImageConversion.LoadImage(t, File.ReadAllBytes(Path.GetFullPath(assetPath))) ? t : null;
    }

    // ───────────── 추가 진단 (기존 Build/Stage.prefab 불변; 아래는 모두 새 메서드) ─────────────
    // 평면/얇은 판 FBX(Stage2/3, Hood/Money/Monster)가 안 보이는 원인 분리용. 누락으로 단정하지 않는다.
    static readonly string[] FlatCandidates = { "SM Prop Stage2", "SM Prop Stage3", "SM Prop Stage Hood", "SM Prop Stage Money", "SM Prop Stage Monster" };
    const string DiagRoot = GenRoot + "/Diagnostics";
    const string DiagPrefabPath = DiagRoot + "/StagePlaneDisplay.prefab";

    [MenuItem("Tools/Combat3D/Stage/Diagnose Selection or Flat FBX (read-only)")]
    public static void DiagnoseMenu() => DiagnoseSelection();

    // 읽기 전용. 씬에서 선택한 GameObject(없으면 평면 후보 FBX 5개)의 MeshRenderer/SkinnedMeshRenderer 진단.
    public static string DiagnoseSelection()
    {
        var targets = new List<GameObject>(Selection.gameObjects);
        if (targets.Count == 0)
            foreach (var p in FindFbx().Where(p => FlatCandidates.Contains(Path.GetFileNameWithoutExtension(p))))
            {
                var g = AssetDatabase.LoadAssetAtPath<GameObject>(p);
                if (g != null) targets.Add(g);
            }
        var sb = new StringBuilder("=== StageAssetSetup.DiagnoseSelection (read-only) ===\n");
        var cam = Camera.main;
        sb.AppendLine(cam != null ? $"Camera.main: pos={cam.transform.position} fwd={cam.transform.forward}" : "Camera.main 없음(카메라 대비 방향은 생략)");
        foreach (var t in targets)
        {
            sb.AppendLine($"--- {t.name} ({AssetDatabase.GetAssetPath(t)})");
            foreach (var r in t.GetComponentsInChildren<Renderer>(true))
            {
                Mesh mesh = null;
                if (r is SkinnedMeshRenderer smr) mesh = smr.sharedMesh;
                else { var mf = r.GetComponent<MeshFilter>(); if (mf != null) mesh = mf.sharedMesh; }
                if (mesh == null) { sb.AppendLine($"  {r.name}: mesh 없음 ({r.GetType().Name})"); continue; }

                var lb = mesh.bounds; var wb = r.bounds;
                // 가장 얇은 로컬 축 = 판의 법선 축 후보
                var ext = lb.size; int thin = ext.x <= ext.y && ext.x <= ext.z ? 0 : (ext.y <= ext.z ? 1 : 2);
                var normals = mesh.normals;
                Vector3 avgN = Vector3.zero; foreach (var n in normals) avgN += n;
                if (normals.Length > 0) avgN.Normalize();
                var worldN = r.transform.TransformDirection(avgN);
                var idx = string.Join("/", Enumerable.Range(0, mesh.subMeshCount).Select(i => $"{mesh.GetIndexCount(i)}({mesh.GetTopology(i)})"));
                sb.AppendLine($"  {r.name}: verts={mesh.vertexCount}, subMeshIndexCounts={idx}, hasNormals={normals.Length > 0}, hasUV={mesh.uv.Length > 0}");
                sb.AppendLine($"    localBounds size={lb.size.ToString("F2")} center={lb.center.ToString("F2")} | worldBounds size={wb.size.ToString("F2")} center={wb.center.ToString("F2")}");
                sb.AppendLine($"    thinnest local axis={"XYZ"[thin]} (extent {ext[thin]:F3}), avg local normal={avgN.ToString("F2")}, avg WORLD normal={worldN.ToString("F2")}");
                if (cam != null && normals.Length > 0)
                    sb.AppendLine($"    dot(worldNormal, toCamera)={Vector3.Dot(worldN, (cam.transform.position - wb.center).normalized):F2} (음수면 카메라가 뒷면을 보는 중 → cull Back이면 안 보임)");
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null) { sb.AppendLine("    material: null"); continue; }
                    string cull = m.HasProperty("_Cull") ? ((UnityEngine.Rendering.CullMode)(int)m.GetFloat("_Cull")).ToString() : "(no _Cull; shader 기본)";
                    sb.AppendLine($"    material {m.name} [{(m.shader != null ? m.shader.name : "null")}] cull={cull}");
                }
            }
        }
        var s = sb.ToString(); Debug.Log(s); return s;
    }

    // 평면 진열 보조 Build. 별도 프리팹(Diagnostics/StagePlaneDisplay.prefab)만 쓴다. Stage.prefab/기존 재질은 건드리지 않는다.
    // 각 FBX마다 4변형을 가로로 나열: as-is / X+90 / X-90 / Y180. 재질은 이 도구 전용 복제(Cull Off)라 앞/뒷면 구분 없이 보인다.
    // (진열 확대 정규화는 하지 않는다. 원본 스케일 유지, 간격만 월드 bounds 기준.)
    [MenuItem("Tools/Combat3D/Stage/Build Plane Display (diagnostic prefab)")]
    public static void BuildPlaneDisplay()
    {
        EnsureFolder(DiagRoot);
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) { Debug.LogError("[StageAssetSetup] URP Lit 없음 — 중단"); return; }
        var rots = new (string tag, Vector3 euler)[] { ("asis", Vector3.zero), ("rotXp90", new Vector3(90, 0, 0)), ("rotXm90", new Vector3(-90, 0, 0)), ("rotY180", new Vector3(0, 180, 0)) };
        var root = new GameObject("StagePlaneDisplay");
        var log = new StringBuilder("=== BuildPlaneDisplay ===\n");
        try
        {
            float z = 0;
            foreach (var path in FindFbx().Where(p => FlatCandidates.Contains(Path.GetFileNameWithoutExtension(p))))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (fbx == null) continue;
                var tex = TexturesFor(path);
                string baseTex = tex.TryGetValue(Role.BaseColor, out var bl) ? bl[0] : null;
                var mat = DiagMaterial(shader, name, baseTex);
                float x = 0, rowDepth = 0;
                foreach (var (tag, euler) in rots)
                {
                    var inst = (GameObject)PrefabUtility.InstantiatePrefab(fbx);
                    inst.name = $"{name}_{tag}";
                    inst.transform.SetParent(root.transform, false);
                    inst.transform.localRotation = Quaternion.Euler(euler);
                    foreach (var r in inst.GetComponentsInChildren<Renderer>(true))
                    { var arr = new Material[r.sharedMaterials.Length]; for (int i = 0; i < arr.Length; i++) arr[i] = mat; r.sharedMaterials = arr; }
                    var rs = inst.GetComponentsInChildren<Renderer>(true);
                    Bounds b = rs.Length > 0 ? rs[0].bounds : new Bounds(); foreach (var r in rs) b.Encapsulate(r.bounds);
                    inst.transform.localPosition = new Vector3(x + b.extents.x - b.center.x, 0, z);
                    x += b.size.x * 1.2f + 1f; rowDepth = Mathf.Max(rowDepth, b.size.z);
                    log.AppendLine($"  {inst.name}: worldBounds size={b.size.ToString("F2")}");
                }
                z += rowDepth * 1.2f + 1f;
            }
            PrefabUtility.SaveAsPrefabAsset(root, DiagPrefabPath);
            log.AppendLine("Saved " + DiagPrefabPath + " (Cull Off 진단 재질. 게임용 재질/Stage.prefab 불변)");
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
        AssetDatabase.Refresh();
        Debug.Log(log.ToString());
    }

    static Material DiagMaterial(Shader shader, string fbxName, string baseTexPath)
    {
        string p = $"{DiagRoot}/{fbxName.Replace(' ', '_')}_DiagDoubleSided.mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(p);
        if (m == null) { m = new Material(shader); AssetDatabase.CreateAsset(m, p); }
        m.shader = shader;
        m.SetFloat("_Cull", 0f); // Off = 양면
        if (baseTexPath != null) { m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(baseTexPath)); m.SetColor("_BaseColor", Color.white); }
        else m.SetColor("_BaseColor", new Color(0.8f, 0.4f, 0.4f)); // 텍스처 없음 → 눈에 띄는 진단 색 (실제 재질 아님)
        EditorUtility.SetDirty(m);
        return m;
    }

    static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        var parent = Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }
}
