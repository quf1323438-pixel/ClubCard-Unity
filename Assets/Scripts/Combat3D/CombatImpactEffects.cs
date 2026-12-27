using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// 전투 명중 순간의 시각·소리 효과와 배경 약dim만 담당한다(combat-direction 소유). 전투 값은 읽지도 쓰지도 않는다.
// [임시 자산] 프로젝트에 명중 VFX/SFX 자산이 없어(2026-12-09 조사: 오디오 0, 파티클 프리팹 0) 절차 생성으로 대신한다.
//   - 머티리얼/오디오 필드에 자산을 넣으면 그대로 교체된다. 참고 게임 그래픽·음원은 추출하지 않았다.
//   - 소리·흔들림 난수는 System.Random(고정 seed)만 쓴다: UnityEngine.Random(규칙 RNG: 치명타·RandomTarget) 순서를 바꾸지 않는다.
// 모든 효과는 unscaled 시간으로 움직인다(타격 정지 중에도 섬광이 진행). ClearAll이 남은 효과·배경 dim을 즉시 복구한다.
public class CombatImpactEffects : MonoBehaviour
{
    public enum Kind { Hit, Kill, Guard, Support, Debuff }

    [Header("교체 가능 자산 (비우면 임시 절차 효과)")]
    [Tooltip("가산 머티리얼. 비우면 Combat3D/ImpactAdditive 셰이더로 생성")]
    public Material additiveMaterial;
    public AudioClip swingClip, launchClip, hitClip, killClip, guardClip, supportClip;
    [Range(0, 1)] public float sfxVolume = 0.7f;

    [Header("명중 섬광")]
    public float flashSize = 1.1f;
    public float flashSeconds = 0.28f;      // PM: .25~.3
    public float killFlashScale = 1.6f;
    public Color hitColor = new Color(1f, 0.82f, 0.6f, 1f);
    public Color killColor = new Color(1f, 0.32f, 0.22f, 1f);
    public Color guardColor = new Color(0.62f, 0.8f, 1f, 1f);
    public Color supportColor = new Color(0.6f, 1f, 0.72f, 1f);
    public Color debuffColor = new Color(0.82f, 0.55f, 1f, 1f);

    [Header("무기 방향 (검 궤적·속도선)")]
    public bool slashEnabled = true;
    public float slashRadius = 0.7f;
    public float slashWidth = 0.14f;
    public float slashSeconds = 0.28f;
    public Color slashColor = new Color(1f, 0.95f, 0.85f, 1f);
    public int speedLines = 5;
    public float speedLineWidth = 0.035f;
    public float speedLineSeconds = 0.28f;
    [Tooltip("속도선 시작: 공격자→명중점 경로의 비율(0=공격자)")]
    [Range(0, 1)] public float speedLineStart = 0.25f;
    public float speedLineSpread = 0.35f;

    [Header("발사체 (궁수·마법사)")]
    public float projectileSize = 0.38f;
    public float projectileArc = 0.25f;
    public Color arrowColor = new Color(1f, 0.93f, 0.7f, 1f);
    public Color spellColor = new Color(0.62f, 0.55f, 1f, 1f);

    [Header("배경 약dim (배우 제외, Renderer MaterialPropertyBlock)")]
    [Tooltip("클로즈업 최대 dim에서 배경 색 배율. 1이면 끔")]
    [Range(0.2f, 1f)] public float stageDimFactor = 0.55f;

    // ── 내부 ──
    Camera cam;
    int layer;
    Material mat;
    Texture2D softTex;
    Mesh quad;
    AudioSource audioSource;
    readonly List<GameObject> live = new List<GameObject>();
    readonly System.Random rng = new System.Random(1209);
    static readonly int ColorId = Shader.PropertyToID("_Color");
    static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

    public int EffectCount { get; private set; }     // 검증용: 생성한 효과 수
    public string LastEffect { get; private set; } = "";
    public bool StageDimmed { get { return dimmed.Count > 0; } }
    public int AudioPlayCount { get; private set; }   // 검증용: PlayOneShot 호출 성공 수
    public string LastSfx { get; private set; } = "";

    public void Setup(Camera camera, int effectLayer)
    {
        cam = camera;
        layer = effectLayer;
    }

    void OnDisable() { ClearAll(); }

    // ── 공개 API ──
    public void PlaySwing() { Play(swingClip, Sfx.Swing, 0.8f); }

    // 발사 시점: 발사체 비행만 표시. 도달 판정·피해는 Director가 도달 시점에 처리한다.
    public void Launch(Vector3 from, Vector3 to, float seconds, bool spell)
    {
        Play(launchClip, Sfx.Launch, 0.8f);
        Remember(StartCoroutine(Projectile(from, to, Mathf.Max(0.02f, seconds), spell ? spellColor : arrowColor)));
    }

    // 명중 기준점 1회: 섬광 + (근접) 검 궤적 + 무기 방향 속도선 + 소리. 같은 프레임에 Director가 Hit·숫자를 붙인다.
    // size: 섬광 지름(m). Director가 대상 몸 높이 × 30~50%로 넘긴다. 0 이하면 flashSize.
    public void HitAt(Vector3 point, Vector3 attackerPoint, Kind kind, bool melee, bool weaponLines, float size = 0f)
    {
        Color c = ColorFor(kind);
        if (size <= 0f) size = flashSize;
        size *= kind == Kind.Kill ? killFlashScale : kind == Kind.Guard ? 0.8f : 1f;
        float slashR = Mathf.Max(slashRadius, size * 0.6f);
        Remember(StartCoroutine(Flash(point, size, flashSeconds * (kind == Kind.Kill ? 1.6f : 1f), c)));
        if (kind == Kind.Kill) Remember(StartCoroutine(Flash(point, size * 0.55f, flashSeconds * 2.4f, new Color(1f, 0.95f, 0.9f, 1f))));
        Vector3 dir = point - attackerPoint;
        if (weaponLines && dir.sqrMagnitude > 1e-4f)
        {
            if (melee && slashEnabled && kind != Kind.Guard) Remember(StartCoroutine(Slash(point, dir, c, slashR)));
            Remember(StartCoroutine(SpeedLines(attackerPoint, point, kind == Kind.Guard ? guardColor : slashColor)));
        }
        switch (kind)
        {
            case Kind.Kill: Play(killClip, Sfx.Kill, 1f); break;
            case Kind.Guard: Play(guardClip, Sfx.Guard, 0.9f); break;
            default: Play(hitClip, Sfx.Hit, 1f); break;
        }
        LastEffect = kind + (melee ? " 근접" : " 원거리") + (weaponLines ? "+방향선" : "");
    }

    // 지원·방어·약화: 발밑 고리 + 짧은 빛. 공격 성공 연출을 재사용하지 않는다.
    public void Pulse(Vector3 foot, float radius, Kind kind)
    {
        Color c = ColorFor(kind);
        Remember(StartCoroutine(Ring(foot + Vector3.up * 0.05f, Mathf.Max(0.3f, radius), c)));
        Remember(StartCoroutine(Flash(foot + Vector3.up * 1.0f, flashSize * 0.6f, 0.2f, new Color(c.r, c.g, c.b, 0.6f))));
        Play(kind == Kind.Guard ? guardClip : supportClip, kind == Kind.Guard ? Sfx.Guard : Sfx.Support, 0.6f);
        LastEffect = "Pulse " + kind;
    }

    // 첫 명중 프레임의 지연(머티리얼·셰이더 첫 사용, 임시 오디오 생성)을 줌인 중에 미리 치른다. 보이지 않는 1회 렌더.
    bool prewarmed;
    public bool Prewarmed { get { return prewarmed; } }
    public const float WarmupSeconds = 0.25f;  // PM: 최소 .25s 동안 실제 렌더
    public void Prewarm(Vector3 at)
    {
        Mat();
        TempClip(Sfx.Hit); TempClip(Sfx.Swing); TempClip(Sfx.Kill); TempClip(Sfx.Guard); TempClip(Sfx.Launch);
        if (prewarmed) return;
        prewarmed = true;
        Remember(StartCoroutine(Flash(at, 0.01f, WarmupSeconds, new Color(0, 0, 0, 0))));
        LineRenderer lr = Line("Prewarm_TEMP", 2, 0.001f, new Color(0, 0, 0, 0));
        lr.SetPosition(0, at); lr.SetPosition(1, at + Vector3.up * 0.01f);
        Remember(StartCoroutine(KillAfter(lr.gameObject, WarmupSeconds)));
    }

    IEnumerator KillAfter(GameObject go, float seconds)
    {
        for (float e = 0; e < seconds; e += Time.unscaledDeltaTime) yield return null;
        Kill(go);
    }

    public void ClearAll()
    {
        StopAllCoroutines();
        for (int i = 0; i < live.Count; i++) if (live[i] != null) Destroy(live[i]);
        live.Clear();
        RestoreStageDim();
    }

    Color ColorFor(Kind k)
    {
        switch (k)
        {
            case Kind.Kill: return killColor;
            case Kind.Guard: return guardColor;
            case Kind.Support: return supportColor;
            case Kind.Debuff: return debuffColor;
        }
        return hitColor;
    }

    void Remember(Coroutine c) { if (c != null) EffectCount++; }

    // ── 배경 약dim ──
    // root 아래 Renderer 중 배우(CombatActor3D)·스포트 빔·파티클·이미 다른 MPB가 있는 것은 건드리지 않는다.
    // 원래 머티리얼 색 × 배율을 MPB로 덮고, 복구는 MPB 제거(머티리얼·씬 값은 바꾸지 않음).
    struct Dimmed { public Renderer r; public Color[] baseColors; public int[] ids; }
    readonly List<Dimmed> dimmed = new List<Dimmed>();
    MaterialPropertyBlock mpb;
    Transform dimRoot;

    public void SetStageDim(Transform root, float k)
    {
        if (root == null || stageDimFactor >= 0.999f) { RestoreStageDim(); return; }
        if (k <= 0.001f) { RestoreStageDim(); return; }
        if (dimRoot != root || dimmed.Count == 0) CaptureStage(root);
        if (mpb == null) mpb = new MaterialPropertyBlock();
        float f = Mathf.Lerp(1f, stageDimFactor, Mathf.Clamp01(k));
        for (int i = 0; i < dimmed.Count; i++)
        {
            Dimmed d = dimmed[i];
            if (d.r == null) continue;
            for (int m = 0; m < d.baseColors.Length; m++)
            {
                if (d.ids[m] == 0) continue;
                mpb.Clear();
                Color c = d.baseColors[m];
                mpb.SetColor(d.ids[m], new Color(c.r * f, c.g * f, c.b * f, c.a));
                d.r.SetPropertyBlock(mpb, m);
            }
        }
    }

    void CaptureStage(Transform root)
    {
        RestoreStageDim();
        dimRoot = root;
        Renderer[] all = root.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < all.Length; i++)
        {
            Renderer r = all[i];
            if (r == null || r is ParticleSystemRenderer || r is LineRenderer || r is TrailRenderer) continue;
            if (r.GetComponentInParent<CombatActor3D>() != null || r.GetComponentInParent<CombatSpotlightBeam>() != null) continue;
            if (r.HasPropertyBlock()) continue; // 다른 소유자의 MPB 보존
            Material[] mats = r.sharedMaterials;
            Dimmed d = new Dimmed { r = r, baseColors = new Color[mats.Length], ids = new int[mats.Length] };
            bool any = false;
            for (int m = 0; m < mats.Length; m++)
            {
                Material mm = mats[m];
                if (mm == null || mm.shader == null || mm.shader.name.StartsWith("Combat3D/")) continue;
                int id = mm.HasProperty(BaseColorId) ? BaseColorId : mm.HasProperty(ColorId) ? ColorId : 0;
                if (id == 0) continue;
                d.ids[m] = id; d.baseColors[m] = mm.GetColor(id); any = true;
            }
            if (any) dimmed.Add(d);
        }
    }

    public void RestoreStageDim()
    {
        for (int i = 0; i < dimmed.Count; i++)
        {
            Renderer r = dimmed[i].r;
            if (r == null) continue;
            for (int m = 0; m < dimmed[i].ids.Length; m++) if (dimmed[i].ids[m] != 0) r.SetPropertyBlock(null, m);
            r.SetPropertyBlock(null);
        }
        dimmed.Clear();
        dimRoot = null;
    }

    // ── 절차 효과 ──
    Material Mat()
    {
        if (additiveMaterial != null) return additiveMaterial;
        if (mat != null) return mat;
        Shader s = Shader.Find("Combat3D/ImpactAdditive");
        if (s == null) s = Shader.Find("Sprites/Default"); // 셰이더 미포함 빌드 대비(알파 블렌드)
        mat = new Material(s) { name = "ImpactAdditive_TEMP" };
        mat.mainTexture = SoftTexture();
        if (mat.HasProperty("_ZTest")) mat.SetFloat("_ZTest", (float)UnityEngine.Rendering.CompareFunction.Always);
        return mat;
    }

    Texture2D SoftTexture()
    {
        if (softTex != null) return softTex;
        const int n = 64;
        softTex = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "ImpactSoft_TEMP", wrapMode = TextureWrapMode.Clamp };
        Color[] px = new Color[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Clamp01(1f - d);
                a = Mathf.Pow(a, 0.7f); // 넓은 밝은 중심(P1: 섬광 중심만 작게 보임 → 퍼짐 확대)
                px[y * n + x] = new Color(1, 1, 1, a);
            }
        softTex.SetPixels(px);
        softTex.Apply(false, true);
        return softTex;
    }

    Mesh Quad()
    {
        if (quad != null) return quad;
        quad = new Mesh { name = "ImpactQuad_TEMP" };
        quad.vertices = new[] { new Vector3(-0.5f, -0.5f), new Vector3(0.5f, -0.5f), new Vector3(-0.5f, 0.5f), new Vector3(0.5f, 0.5f) };
        quad.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) };
        quad.colors = new[] { Color.white, Color.white, Color.white, Color.white };
        quad.triangles = new[] { 0, 2, 1, 2, 3, 1 };
        quad.RecalculateBounds();
        return quad;
    }

    GameObject NewObject(string name)
    {
        GameObject go = new GameObject(name);
        go.layer = layer;
        go.transform.SetParent(transform, true);
        live.Add(go);
        return go;
    }

    void Kill(GameObject go) { if (go != null) { live.Remove(go); Destroy(go); } }

    Quaternion Facing() { return cam != null ? cam.transform.rotation : Quaternion.identity; }

    MeshRenderer Billboard(string name, Vector3 at, out MaterialPropertyBlock block)
    {
        GameObject go = NewObject(name);
        go.transform.position = at;
        go.AddComponent<MeshFilter>().sharedMesh = Quad();
        MeshRenderer mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = Mat();
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        mr.receiveShadows = false;
        block = new MaterialPropertyBlock();
        return mr;
    }

    LineRenderer Line(string name, int points, float width, Color color)
    {
        GameObject go = NewObject(name);
        LineRenderer lr = go.AddComponent<LineRenderer>();
        lr.sharedMaterial = Mat();
        lr.useWorldSpace = true;
        lr.positionCount = points;
        lr.widthMultiplier = width;
        lr.textureMode = LineTextureMode.Stretch;
        lr.alignment = LineAlignment.View;
        lr.numCapVertices = 2;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.receiveShadows = false;
        lr.startColor = lr.endColor = color;
        return lr;
    }

    IEnumerator Flash(Vector3 at, float size, float seconds, Color c)
    {
        MaterialPropertyBlock b;
        MeshRenderer mr = Billboard("ImpactFlash_TEMP", at, out b);
        Transform t = mr.transform;
        for (float e = 0; e < seconds; e += Time.unscaledDeltaTime)
        {
            float k = e / seconds;
            t.rotation = Facing();
            t.localScale = Vector3.one * size * Mathf.Lerp(0.7f, 1.2f, 1f - (1f - k) * (1f - k));
            b.SetColor(ColorId, new Color(c.r * 1.6f, c.g * 1.6f, c.b * 1.6f, c.a * (1f - k)));
            mr.SetPropertyBlock(b);
            yield return null;
        }
        Kill(mr.gameObject);
    }

    // 명중점을 가로지르는 한 번의 호. 방향은 공격자→대상 화면 방향을 따른다(무기 방향 읽기).
    IEnumerator Slash(Vector3 center, Vector3 dir, Color tint, float radius)
    {
        const int n = 14;
        LineRenderer lr = Line("Slash_TEMP", n, slashWidth, slashColor);
        lr.widthCurve = new AnimationCurve(new Keyframe(0, 0.15f), new Keyframe(0.55f, 1f), new Keyframe(1, 0.1f));
        Vector3 right = cam != null ? cam.transform.right : Vector3.right;
        Vector3 up = cam != null ? cam.transform.up : Vector3.up;
        float side = Vector3.Dot(dir, right) >= 0 ? 1f : -1f; // 왼쪽→오른쪽 공격이면 +
        Vector3[] pts = new Vector3[n];
        float reveal = slashSeconds * 0.35f;
        for (float e = 0; e < slashSeconds; e += Time.unscaledDeltaTime)
        {
            float shown = Mathf.Clamp01(e / reveal);
            for (int i = 0; i < n; i++)
            {
                float u = i / (float)(n - 1) * shown;
                float a = Mathf.Lerp(125f, -35f, u) * Mathf.Deg2Rad; // 위→아래로 베는 호
                pts[i] = center + (right * (-Mathf.Cos(a) * side) + up * Mathf.Sin(a)) * radius;
            }
            lr.SetPositions(pts);
            float fade = e < reveal ? 1f : 1f - (e - reveal) / (slashSeconds - reveal);
            Color c = Color.Lerp(slashColor, tint, 0.25f); c.a = Mathf.Clamp01(fade);
            lr.startColor = lr.endColor = c;
            yield return null;
        }
        Kill(lr.gameObject);
    }

    // 참고 영상처럼 무기 진행 방향의 가는 선 몇 개(공격자 쪽에서 명중점으로).
    IEnumerator SpeedLines(Vector3 from, Vector3 to, Color color)
    {
        int count = Mathf.Max(0, speedLines);
        if (count == 0) yield break;
        Vector3 dir = to - from;
        Vector3 view = cam != null ? cam.transform.forward : Vector3.forward;
        Vector3 perp = Vector3.Cross(dir.normalized, view).normalized;
        Vector3 perp2 = Vector3.Cross(dir.normalized, perp).normalized;
        LineRenderer[] lines = new LineRenderer[count];
        Vector3[] a = new Vector3[count], b = new Vector3[count];
        for (int i = 0; i < count; i++)
        {
            float o1 = (float)(rng.NextDouble() * 2 - 1) * speedLineSpread, o2 = (float)(rng.NextDouble() * 2 - 1) * speedLineSpread * 0.4f;
            Vector3 off = perp * o1 + perp2 * o2;
            float start = speedLineStart + (float)rng.NextDouble() * 0.2f;
            a[i] = from + dir * start + off;
            b[i] = to - dir.normalized * 0.15f + off * 0.35f;
            lines[i] = Line("SpeedLine_TEMP", 2, speedLineWidth * (0.6f + (float)rng.NextDouble() * 0.8f), color);
            lines[i].widthCurve = new AnimationCurve(new Keyframe(0, 0.2f), new Keyframe(1, 1f));
            lines[i].SetPosition(0, a[i]); lines[i].SetPosition(1, b[i]);
        }
        for (float e = 0; e < speedLineSeconds; e += Time.unscaledDeltaTime)
        {
            float k = e / speedLineSeconds;
            for (int i = 0; i < count; i++)
            {
                if (lines[i] == null) continue;
                Color c = color; c.a = 0.85f * (1f - k);
                lines[i].startColor = new Color(c.r, c.g, c.b, 0f);
                lines[i].endColor = c;
                lines[i].SetPosition(0, Vector3.Lerp(a[i], b[i], k * 0.6f)); // 꼬리가 명중점 쪽으로 따라간다
            }
            yield return null;
        }
        for (int i = 0; i < count; i++) if (lines[i] != null) Kill(lines[i].gameObject);
    }

    IEnumerator Projectile(Vector3 from, Vector3 to, float seconds, Color c)
    {
        MaterialPropertyBlock b;
        MeshRenderer head = Billboard("Projectile_TEMP", from, out b);
        head.transform.localScale = Vector3.one * projectileSize;
        b.SetColor(ColorId, new Color(c.r * 1.5f, c.g * 1.5f, c.b * 1.5f, 1f));
        head.SetPropertyBlock(b);
        LineRenderer trail = Line("ProjectileTrail_TEMP", 2, projectileSize * 0.3f, c);
        trail.widthCurve = new AnimationCurve(new Keyframe(0, 0.1f), new Keyframe(1, 1f));
        for (float e = 0; e < seconds; e += Time.unscaledDeltaTime)
        {
            float k = e / seconds;
            Vector3 p = Vector3.Lerp(from, to, k) + Vector3.up * projectileArc * 4f * k * (1f - k);
            head.transform.position = p;
            head.transform.rotation = Facing();
            Vector3 tail = Vector3.Lerp(from, p, 0.55f);
            trail.SetPosition(0, tail); trail.SetPosition(1, p);
            trail.startColor = new Color(c.r, c.g, c.b, 0f); trail.endColor = c;
            yield return null;
        }
        Kill(head.gameObject);
        Kill(trail.gameObject);
    }

    IEnumerator Ring(Vector3 center, float radius, Color c)
    {
        const int n = 40;
        LineRenderer lr = Line("Ring_TEMP", n, 0.06f, c);
        lr.loop = true;
        lr.alignment = LineAlignment.TransformZ;
        lr.transform.rotation = Quaternion.Euler(90f, 0, 0);
        const float seconds = 0.45f;
        Vector3[] pts = new Vector3[n];
        for (float e = 0; e < seconds; e += Time.unscaledDeltaTime)
        {
            float k = e / seconds;
            float r = radius * Mathf.Lerp(0.5f, 1.15f, 1f - (1f - k) * (1f - k));
            for (int i = 0; i < n; i++)
            {
                float a = i / (float)n * Mathf.PI * 2f;
                pts[i] = center + new Vector3(Mathf.Cos(a) * r, 0, Mathf.Sin(a) * r);
            }
            lr.SetPositions(pts);
            Color cc = c; cc.a = 0.9f * (1f - k);
            lr.startColor = lr.endColor = cc;
            yield return null;
        }
        Kill(lr.gameObject);
    }

    // ── 소리: 자산 우선, 없으면 임시 절차 클립(한 번 생성 후 재사용) ──
    enum Sfx { Swing, Launch, Hit, Kill, Guard, Support }
    readonly Dictionary<Sfx, AudioClip> tempClips = new Dictionary<Sfx, AudioClip>();

    void Play(AudioClip asset, Sfx kind, float volume)
    {
        if (sfxVolume <= 0f) return;
        // GameAudio가 공격·피격 소리를 맡으면 임시 절차 소리는 내지 않는다(방어·지원 소리는 유지).
        if (asset == null && GameAudio.HandlesCombat && kind != Sfx.Guard && kind != Sfx.Support) return;
        if (audioSource == null)
        {
            audioSource = gameObject.GetComponent<AudioSource>();
            if (audioSource == null) audioSource = gameObject.AddComponent<AudioSource>();
            audioSource.playOnAwake = false;
            audioSource.spatialBlend = 0f;
            audioSource.ignoreListenerPause = false;
        }
        AudioClip clip = asset != null ? asset : TempClip(kind);
        if (clip == null) return;
        audioSource.PlayOneShot(clip, sfxVolume * volume);
        AudioPlayCount++;
        LastSfx = kind + (asset != null ? " 자산 " : " 임시 ") + clip.name;
    }

    AudioClip TempClip(Sfx kind)
    {
        AudioClip clip;
        if (tempClips.TryGetValue(kind, out clip) && clip != null) return clip;
        const int rate = 44100;
        float seconds = kind == Sfx.Kill ? 0.4f : kind == Sfx.Swing ? 0.22f : kind == Sfx.Support ? 0.35f : 0.2f;
        int n = Mathf.CeilToInt(seconds * rate);
        float[] d = new float[n];
        System.Random r = new System.Random(77 + (int)kind); // 결정적·규칙 RNG와 분리
        float lp = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)rate, k = t / seconds;
            float noise = (float)(r.NextDouble() * 2 - 1);
            float v = 0f;
            switch (kind)
            {
                case Sfx.Swing: lp += (noise - lp) * Mathf.Lerp(0.05f, 0.35f, k); v = lp * Mathf.Sin(Mathf.PI * k) * 1.6f; break;
                case Sfx.Launch: v = Mathf.Sin(2 * Mathf.PI * Mathf.Lerp(900f, 280f, k) * t) * Mathf.Exp(-t * 14f) * 0.6f + noise * 0.15f * Mathf.Exp(-t * 30f); break;
                case Sfx.Hit: v = noise * Mathf.Exp(-t * 32f) * 0.8f + Mathf.Sin(2 * Mathf.PI * 95f * t) * Mathf.Exp(-t * 16f); break;
                case Sfx.Kill: v = noise * Mathf.Exp(-t * 18f) * 0.7f + Mathf.Sin(2 * Mathf.PI * Mathf.Lerp(80f, 45f, k) * t) * Mathf.Exp(-t * 7f); break;
                case Sfx.Guard: v = (Mathf.Sin(2 * Mathf.PI * 520f * t) + Mathf.Sin(2 * Mathf.PI * 785f * t) * 0.6f + Mathf.Sin(2 * Mathf.PI * 1170f * t) * 0.35f) * Mathf.Exp(-t * 13f) * 0.45f; break;
                case Sfx.Support: v = Mathf.Sin(2 * Mathf.PI * Mathf.Lerp(440f, 880f, k) * t) * Mathf.Sin(Mathf.PI * k) * 0.35f; break;
            }
            d[i] = Mathf.Clamp(v, -1f, 1f);
        }
        clip = AudioClip.Create("TEMP_" + kind, n, 1, rate, false);
        clip.SetData(d, 0);
        tempClips[kind] = clip;
        return clip;
    }

    void OnDestroy()
    {
        if (mat != null) Destroy(mat);
        if (softTex != null) Destroy(softTex);
        if (quad != null) Destroy(quad);
        foreach (var c in tempClips.Values) if (c != null) Destroy(c);
    }
}
