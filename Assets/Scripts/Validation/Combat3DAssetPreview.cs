using UnityEngine;

// 제공 자산을 직접 재생하는 검증 씬 전용. 전투 피해/턴 데이터에 접근하지 않는다.
public class Combat3DAssetPreview : MonoBehaviour
{
    public GameObject[] actors;
    public AnimationClip[] attacks;
    public AnimationClip[] hits;
    public TMPro.TMP_Text label;
    public Camera previewCamera;
    public GameObject diagnosticFloor;
    public int selected;
    public bool playing;
    public bool hit;
    public float sampleTime;
    public float speed = 1f;
    Transform[][] bones;
    Vector3[][] positions, scales;
    Quaternion[][] rotations;

    void Awake()
    {
        bones = new Transform[actors.Length][];
        positions = new Vector3[actors.Length][];
        scales = new Vector3[actors.Length][];
        rotations = new Quaternion[actors.Length][];
        for (int i = 0; i < actors.Length; i++)
        {
            bones[i] = actors[i].GetComponentsInChildren<Transform>(true);
            positions[i] = new Vector3[bones[i].Length];
            scales[i] = new Vector3[bones[i].Length];
            rotations[i] = new Quaternion[bones[i].Length];
            for (int j = 0; j < bones[i].Length; j++)
            {
                positions[i][j] = bones[i][j].localPosition;
                scales[i][j] = bones[i][j].localScale;
                rotations[i][j] = bones[i][j].localRotation;
            }
            foreach (var animator in actors[i].GetComponentsInChildren<Animator>(true)) animator.enabled = false;
        }
        Select(0);
    }

    public void Select(int index)
    {
        if (index < 0 || index >= actors.Length) return;
        Stop();
        selected = index;
        for (int i = 0; i < actors.Length; i++) actors[i].SetActive(i == selected);
        FrameSelection();
        RefreshLabel();
    }

    // 평면 소품은 메시의 앞면에서 관찰한다. 원본 방향·재질을 바꾸지 않는다.
    void FrameSelection()
    {
        if (diagnosticFloor != null) diagnosticFloor.SetActive(selected < 6);
        if (previewCamera == null) return;
        if (selected < 6)
        {
            previewCamera.transform.position = new Vector3(3, 2, -6);
            previewCamera.transform.LookAt(new Vector3(0, 1, 0));
            previewCamera.orthographicSize = 1.7f;
            return;
        }
        var filter = actors[selected].GetComponentInChildren<MeshFilter>();
        if (filter == null || filter.sharedMesh == null) return;
        var vertices = filter.sharedMesh.vertices;
        var triangles = filter.sharedMesh.triangles;
        Vector3 normal = Vector3.forward;
        float largest = 0;
        for (int i = 0; i < triangles.Length; i += 3)
        {
            Vector3 a = filter.transform.TransformPoint(vertices[triangles[i]]);
            Vector3 b = filter.transform.TransformPoint(vertices[triangles[i + 1]]);
            Vector3 c = filter.transform.TransformPoint(vertices[triangles[i + 2]]);
            Vector3 cross = Vector3.Cross(b - a, c - a);
            if (cross.sqrMagnitude > largest) { largest = cross.sqrMagnitude; normal = cross.normalized; }
        }
        var bounds = filter.GetComponent<Renderer>().bounds;
        previewCamera.transform.position = bounds.center + normal * 10;
        previewCamera.transform.LookAt(bounds.center, Mathf.Abs(normal.y) > .9f ? Vector3.forward : Vector3.up);
        previewCamera.orthographicSize = Mathf.Max(.1f, bounds.extents.magnitude * .9f);
    }

    public void Attack() { hit = false; playing = true; sampleTime = 0; }
    public void Hit() { hit = true; playing = true; sampleTime = 0; }
    public void NextStage() { Select(selected < 6 || selected + 1 >= actors.Length ? 6 : selected + 1); }
    public void Stop()
    {
        playing = false;
        sampleTime = 0;
        if (bones == null) return;
        for (int i = 0; i < bones.Length; i++)
            for (int j = 0; j < bones[i].Length; j++)
            {
                bones[i][j].localPosition = positions[i][j];
                bones[i][j].localRotation = rotations[i][j];
                bones[i][j].localScale = scales[i][j];
            }
    }

    void Update()
    {
        if (playing)
        {
            var clip = hit ? hits[selected] : attacks[selected];
            if (clip != null && clip.length > 0)
            {
                sampleTime = Mathf.Repeat(sampleTime + Time.unscaledDeltaTime * speed, clip.length);
                Sample(sampleTime, hit);
            }
        }
        RefreshLabel();
    }

    public void Sample(float time, bool isHit = false)
    {
        hit = isHit;
        var clip = isHit ? hits[selected] : attacks[selected];
        sampleTime = time;
        var animator = actors[selected].GetComponentInChildren<Animator>(true);
        if (clip != null && animator != null) clip.SampleAnimation(animator.gameObject, Mathf.Clamp(time, 0, clip.length));
        RefreshLabel();
    }

    void RefreshLabel()
    {
        var clip = hit ? hits[selected] : attacks[selected];
        if (label != null) label.text = actors[selected].name + " · " + (hit ? "피격" : "공격") +
            "  " + sampleTime.ToString("0.00") + " / " + (clip != null ? clip.length.ToString("0.00") : "미제공") +
            "초\n검증용 원본 클립 · Idle/사망/지원 전용 동작은 미제공";
    }
}
