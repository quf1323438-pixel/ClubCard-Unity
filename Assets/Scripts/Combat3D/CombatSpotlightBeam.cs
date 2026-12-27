using UnityEngine;
using UnityEngine.Rendering;

// 스포트라이트 1개에 딸린 공기 중 빔(원뿔대) + 바닥 빛 고임. CombatSpotlightController가 풀로 소유·배치한다.
// 메시·재질은 컨트롤러가 1벌씩 공유(누적 없음). 개체별 색/alpha는 MaterialPropertyBlock으로만 바꾼다.
public class CombatSpotlightBeam : MonoBehaviour
{
    public static readonly int ColorId = Shader.PropertyToID("_Color");
    public static readonly int AlphaId = Shader.PropertyToID("_Alpha");
    public static readonly int TopRatioId = Shader.PropertyToID("_TopRatio");
    public static readonly int SideFadeId = Shader.PropertyToID("_SideFade");
    public static readonly int TipFadeId = Shader.PropertyToID("_TipFade");
    public static readonly int FloorFadeId = Shader.PropertyToID("_FloorFade");
    public static readonly int PoolSoftId = Shader.PropertyToID("_PoolSoft");

    MeshRenderer coneRenderer, poolRenderer;
    Transform cone, pool;
    MaterialPropertyBlock coneBlock, poolBlock;

    public bool Visible { get; private set; }

    public static CombatSpotlightBeam Create(Transform parent, int index, int layer, Mesh coneMesh, Material coneMat, Mesh poolMesh, Material poolMat)
    {
        GameObject go = new GameObject("Beam_" + index);
        go.layer = layer;
        go.transform.SetParent(parent, false);
        CombatSpotlightBeam b = go.AddComponent<CombatSpotlightBeam>();
        b.cone = MakePart(go.transform, "Cone", layer, coneMesh, coneMat, out b.coneRenderer);
        b.pool = MakePart(go.transform, "FloorPool", layer, poolMesh, poolMat, out b.poolRenderer);
        b.coneBlock = new MaterialPropertyBlock();
        b.poolBlock = new MaterialPropertyBlock();
        b.Hide();
        return b;
    }

    static Transform MakePart(Transform parent, string name, int layer, Mesh mesh, Material mat, out MeshRenderer mr)
    {
        GameObject go = new GameObject(name);
        go.layer = layer;
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        mr.lightProbeUsage = LightProbeUsage.Off;
        mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
        mr.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        mr.allowOcclusionWhenDynamic = false;
        return go.transform;
    }

    public void SetLayer(int layer)
    {
        if (gameObject.layer == layer) return;
        gameObject.layer = layer; cone.gameObject.layer = layer; pool.gameObject.layer = layer;
    }

    // apex: 빔 위 끝(좁은 쪽). floorCenter: 바닥 중심(발). baseRadius: 바닥 빔 반경. poolRadius: 바닥 고임 반경.
    public void Show(Vector3 apex, Vector3 floorCenter, float baseRadius, float poolRadius, Color color,
                     float beamAlpha, float poolAlpha, float topRatio, float sideFade, float tipFade, float floorFade, float poolSoft)
    {
        Vector3 axis = floorCenter - apex;
        float length = axis.magnitude;
        bool beamOn = beamAlpha > 0.0005f && length > 0.01f && baseRadius > 0.001f;
        bool poolOn = poolAlpha > 0.0005f && poolRadius > 0.001f;
        if (beamOn)
        {
            cone.SetPositionAndRotation(apex, Quaternion.LookRotation(axis / length, Vector3.up));
            cone.localScale = new Vector3(baseRadius, baseRadius, length);
            coneBlock.SetColor(ColorId, color);
            coneBlock.SetFloat(AlphaId, beamAlpha);
            coneBlock.SetFloat(TopRatioId, topRatio);
            coneBlock.SetFloat(SideFadeId, sideFade);
            coneBlock.SetFloat(TipFadeId, tipFade);
            coneBlock.SetFloat(FloorFadeId, floorFade);
            coneRenderer.SetPropertyBlock(coneBlock);
        }
        if (poolOn)
        {
            pool.SetPositionAndRotation(floorCenter, Quaternion.identity);
            pool.localScale = new Vector3(poolRadius, 1f, poolRadius);
            poolBlock.SetColor(ColorId, color);
            poolBlock.SetFloat(AlphaId, poolAlpha);
            poolBlock.SetFloat(PoolSoftId, poolSoft);
            poolRenderer.SetPropertyBlock(poolBlock);
        }
        coneRenderer.enabled = beamOn;
        poolRenderer.enabled = poolOn;
        Visible = beamOn || poolOn;
    }

    public void Hide()
    {
        if (coneRenderer != null) coneRenderer.enabled = false;
        if (poolRenderer != null) poolRenderer.enabled = false;
        Visible = false;
    }

    // ── 공유 리소스 생성(컨트롤러가 1회 호출, OnDestroy에서 파괴) ──

    // 단위 원기둥: xy 단위원, z 0(위 끝)..1(바닥), uv.y = z. 원뿔대 변형은 셰이더(_TopRatio). 옆면만(뚜껑 없음).
    public static Mesh BuildConeMesh(int segments = 32, int rings = 6)
    {
        segments = Mathf.Max(8, segments); rings = Mathf.Max(1, rings);
        int cols = segments + 1;
        Vector3[] v = new Vector3[cols * (rings + 1)];
        Vector2[] uv = new Vector2[v.Length];
        for (int r = 0; r <= rings; r++)
        {
            float z = r / (float)rings;
            for (int s = 0; s <= segments; s++)
            {
                float t = s / (float)segments * Mathf.PI * 2f;
                int i = r * cols + s;
                v[i] = new Vector3(Mathf.Cos(t), Mathf.Sin(t), z);
                uv[i] = new Vector2(s / (float)segments, z);
            }
        }
        int[] tri = new int[segments * rings * 6];
        int k = 0;
        for (int r = 0; r < rings; r++)
            for (int s = 0; s < segments; s++)
            {
                int a = r * cols + s, b = a + 1, c = a + cols, d = c + 1;
                // 법선 cross(b-a, c-a)가 바깥쪽 = 앞면. Cull Front → 카메라에서 먼 뒤쪽 반원만 보임.
                tri[k++] = a; tri[k++] = b; tri[k++] = c;
                tri[k++] = b; tri[k++] = d; tri[k++] = c;
            }
        Mesh m = new Mesh { name = "Combat3D_SpotBeamCone", hideFlags = HideFlags.DontSave };
        m.vertices = v; m.uv = uv; m.triangles = tri;
        // 셰이더가 정점 xy를 최대 1배로 줄이므로 원기둥 bounds가 원뿔대를 덮는다.
        m.bounds = new Bounds(new Vector3(0, 0, 0.5f), new Vector3(2f, 2f, 1f));
        return m;
    }

    // 바닥 원판용 사각형: XZ 평면, -1..1, uv = 위치(-1..1). 위를 향한다.
    public static Mesh BuildPoolMesh()
    {
        Mesh m = new Mesh { name = "Combat3D_SpotBeamPool", hideFlags = HideFlags.DontSave };
        m.vertices = new[] { new Vector3(-1, 0, -1), new Vector3(-1, 0, 1), new Vector3(1, 0, 1), new Vector3(1, 0, -1) };
        m.uv = new[] { new Vector2(-1, -1), new Vector2(-1, 1), new Vector2(1, 1), new Vector2(1, -1) };
        m.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        m.RecalculateBounds();
        return m;
    }

    public static Material BuildMaterial(Shader shader, bool cone)
    {
        Material m = new Material(shader) { name = cone ? "Combat3D_SpotBeamCone" : "Combat3D_SpotBeamPool", hideFlags = HideFlags.DontSave };
        m.SetFloat("_Shape", cone ? 0f : 1f);
        m.SetFloat("_Cull", cone ? (float)CullMode.Front : (float)CullMode.Off);
        m.renderQueue = (int)RenderQueue.Transparent + (cone ? 1 : 0); // 바닥 고임 먼저, 빔 나중
        return m;
    }
}
