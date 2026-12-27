using UnityEngine;

// Scene 기반 전투의 배우 배치 지점 하나(PlayerSpawn 또는 EnemySlot1~3)에 붙는다. scene-actors 소유.
// CombatSceneRig(무대 담당)의 playerSpawn / enemySlots[i] Transform에 붙이며, Rig 파일에는 필드를 추가하지 않는다.
//
// 배치 기준 (사용자 편집 지점)
//  1) 이 Spawn 오브젝트 자체의 Transform 위치·회전·scale = 배우 발 위치·방향·크기의 기준(주 편집 지점).
//     초기값은 무대 설치 도구가 굽는다: PlayerSpawn scale 0.85 yaw 20 / EnemySlot1~3 scale 0.72·0.72·0.76 yaw 230.
//     종류별 yaw/scale을 코드에서 다시 곱하지 않는다(중복 설정 없음). 슬롯 번호는 왼쪽부터 고정.
//  2) 수동 오프셋(선택) = Spawn 로컬에서 더하는 위치·회전·배율. 기본 0/0/1이면 Spawn Transform 그대로.
//     Edit Mode 프리뷰 자식을 Scene에서 직접 옮기면 이 값이 자동으로 바뀐다. Play 모델에도 같은 값이 적용된다.
//
// Edit Mode 프리뷰
//  - preview는 Spawn의 자식으로 씬에 저장된 모델(EditorOnly 태그)이다. 로컬 자세 = 수동 오프셋.
//  - Play가 시작되면 프리뷰는 꺼지고(삭제하지 않음) 실제 전투 개체 모델이 같은 기준으로 생성된다 → 겹쳐 그려지지 않는다.
//  - 프리뷰를 지워도 오프셋 값은 이 컴포넌트에 남는다(빌드에서 EditorOnly 프리뷰가 빠져도 같은 위치).
[ExecuteAlways]
[DisallowMultipleComponent]
public class CombatSceneActorSlot : MonoBehaviour
{
    [Tooltip("플레이어 스폰이면 켬. 몬스터 슬롯이면 끔.")]
    public bool player;
    [Tooltip("몬스터 슬롯 번호(왼쪽부터 0,1,2 고정). 사망·소환으로 재정렬하지 않는다.")]
    public int index;

    [Header("수동 오프셋 (Spawn 로컬, 프리뷰 자식 자세와 동기화)")]
    public Vector3 positionOffset = Vector3.zero;
    public Vector3 rotationOffset = Vector3.zero; // 오일러(도)
    [Tooltip("Spawn scale에 곱하는 균일 배율.")]
    public float scaleMultiplier = 1f;

    [Header("Edit Mode 프리뷰 (설치 도구가 채움)")]
    public Transform preview;
    [Tooltip("프리뷰 모델 종류. 플레이어=CharacterClass, 몬스터=MonsterKind 정수. 바꾼 뒤 'Rebuild Previews' 실행.")]
    public int previewKind;

    bool fieldsChanged = true;

    public float SafeScaleMultiplier { get { return Mathf.Max(0.01f, scaleMultiplier); } }
    public Quaternion LocalRotation { get { return Quaternion.Euler(rotationOffset); } }

    // 월드 자세. scale은 Spawn lossyScale.y 기준(균일 scale 권장).
    public void WorldPose(out Vector3 position, out Quaternion rotation, out float worldScale)
    {
        position = transform.TransformPoint(positionOffset);
        rotation = transform.rotation * LocalRotation;
        worldScale = Mathf.Abs(transform.lossyScale.y) * SafeScaleMultiplier;
    }

    // 슬롯 컴포넌트가 없는 Spawn은 Transform 그대로(오프셋 0).
    public static void WorldPose(Transform spawn, out Vector3 position, out Quaternion rotation, out float worldScale)
    {
        CombatSceneActorSlot slot = spawn != null ? spawn.GetComponent<CombatSceneActorSlot>() : null;
        if (slot != null) { slot.WorldPose(out position, out rotation, out worldScale); return; }
        position = spawn != null ? spawn.position : Vector3.zero;
        rotation = spawn != null ? spawn.rotation : Quaternion.identity;
        worldScale = spawn != null ? Mathf.Abs(spawn.lossyScale.y) : 1f;
    }

    public void HidePreview()
    {
        if (preview != null && preview.gameObject.activeSelf) preview.gameObject.SetActive(false);
    }

    void Awake()
    {
        // 런타임에는 저장된 프리뷰를 끈다(실제 모델과 중복 표시 방지). 씬 파일은 바뀌지 않는다.
        if (Application.isPlaying) HidePreview();
    }

    void OnValidate()
    {
        fieldsChanged = true;
    }

#if UNITY_EDITOR
    // Edit Mode 양방향 동기화: Inspector 값 변경 → 프리뷰 이동 / 프리뷰 직접 편집 → 값 갱신.
    void Update()
    {
        if (Application.isPlaying || preview == null || preview.parent != transform) return;
        if (fieldsChanged)
        {
            fieldsChanged = false;
            ApplyPreview();
            return;
        }
        Vector3 s = preview.localScale;
        bool moved = (preview.localPosition - positionOffset).sqrMagnitude > 1e-8f
            || Quaternion.Angle(preview.localRotation, LocalRotation) > 0.01f
            || Mathf.Abs(s.y - SafeScaleMultiplier) > 1e-5f;
        if (!moved) return;
        UnityEditor.Undo.RecordObject(this, "Scene Actor Slot Offset");
        positionOffset = preview.localPosition;
        rotationOffset = preview.localEulerAngles;
        scaleMultiplier = Mathf.Max(0.01f, s.y);
        UnityEditor.EditorUtility.SetDirty(this);
        if (Mathf.Abs(s.x - s.y) > 1e-5f || Mathf.Abs(s.z - s.y) > 1e-5f) ApplyPreview(); // 비균일 scale은 균일로 정리
    }

    void ApplyPreview()
    {
        Vector3 ls = Vector3.one * SafeScaleMultiplier;
        if ((preview.localPosition - positionOffset).sqrMagnitude <= 1e-10f && Quaternion.Angle(preview.localRotation, LocalRotation) <= 0.001f
            && (preview.localScale - ls).sqrMagnitude <= 1e-10f) return;
        UnityEditor.Undo.RecordObject(preview, "Scene Actor Slot Preview Pose");
        preview.localPosition = positionOffset;
        preview.localRotation = LocalRotation;
        preview.localScale = ls;
    }

    void OnDrawGizmos()
    {
        Gizmos.color = player ? new Color(0.3f, 0.8f, 1f, 0.9f) : new Color(1f, 0.55f, 0.3f, 0.9f);
        Vector3 p = transform.TransformPoint(positionOffset);
        Gizmos.DrawWireSphere(p, 0.25f);
        Gizmos.DrawLine(p, p + transform.rotation * LocalRotation * Vector3.forward * 0.6f);
    }
#endif
}
