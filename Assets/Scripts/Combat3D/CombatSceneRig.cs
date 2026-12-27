using UnityEngine;

// Scene 기반 전투 무대 리그(scene-stage 소유). 씬 루트 "SceneCombat"에 붙고 저장된 무대/배치 지점/카메라 참조를 보유한다.
// - 카메라 기본 자세 = 씬에 저장한 battleCamera Transform/Camera 자체. Play 최초 활성화 때 복귀 스냅샷을 1회 잡는다.
//   Composition/Environment는 이 값을 덮어쓰지 않는다(중복 Inspector 설정 없음).
// - SetBattleActive: 전투 카메라 화면 직접 출력(targetTexture=null) on/off, 배경 카메라 비활성·원복, 다른 카메라에서 stageLayer 제외.
// - 편집 지점: SceneCombat/BattleCamera(구도), Stage/*(무대), Actors/PlayerSpawn·EnemySlot1~3(배우 위치·회전·scale).
public class CombatSceneRig : MonoBehaviour
{
    public Camera battleCamera;
    public Camera backgroundCamera;
    public Transform stageRoot;
    public Transform actorsRoot;
    public Transform playerSpawn;
    public Transform[] enemySlots = new Transform[3]; // 정확히 3개, 왼쪽부터 고정 번호
    public int stageLayer = 30;
    [Tooltip("전투 중 배경 카메라를 끈다(전투 카메라가 화면 전체를 불투명하게 덮으므로 중복 렌더 제거). 종료 시 원래 상태로 복구.")]
    public bool disableBackgroundInBattle = true;
    [Tooltip("stageLayer를 빼줄 추가 카메라(명시 목록만). 미리보기 RT 카메라 등 목록 밖 카메라는 건드리지 않는다.")]
    public Camera[] maskOtherCameras = new Camera[0];

    bool homeCaptured;
    Vector3 homePos;
    Quaternion homeRot = Quaternion.identity;
    float homeFov = 60f;

    bool bgSaved;
    bool bgEnabled;
    int bgMask;

    public int StageMask { get { return 1 << stageLayer; } }
    public bool BattleActive { get; private set; }

    // 스냅샷 전(Edit Mode 등)에는 현재 저장된 카메라 값을 그대로 돌려준다.
    public Vector3 HomePosition { get { return homeCaptured || battleCamera == null ? homePos : battleCamera.transform.position; } }
    public Quaternion HomeRotation { get { return homeCaptured || battleCamera == null ? homeRot : battleCamera.transform.rotation; } }
    public float HomeFov { get { return homeCaptured || battleCamera == null ? homeFov : battleCamera.fieldOfView; } }

    void Awake()
    {
        if (!Application.isPlaying) return;
        CaptureCameraHome(false);
        HideStageFromOtherCameras(); // Title/첫 Map부터 무대 누출 방지(전투 활성까지 미루지 않음)
    }

    void OnDisable()
    {
        if (Application.isPlaying && BattleActive) SetBattleActive(false);
    }

    public void CaptureCameraHome(bool force = false)
    {
        if (battleCamera == null || (homeCaptured && !force)) return;
        homePos = battleCamera.transform.position;
        homeRot = battleCamera.transform.rotation;
        homeFov = battleCamera.fieldOfView;
        homeCaptured = true;
    }

    public void RestoreCameraHome()
    {
        if (battleCamera == null) return;
        if (!homeCaptured) CaptureCameraHome(false);
        battleCamera.transform.SetPositionAndRotation(homePos, homeRot);
        battleCamera.fieldOfView = homeFov;
    }

    public void SetBattleActive(bool active)
    {
        if (battleCamera != null)
        {
            CaptureCameraHome(false);
            battleCamera.targetTexture = null; // 화면 직접 출력
            if (active)
            {
                battleCamera.cullingMask |= StageMask;
                if (backgroundCamera != null && battleCamera.depth <= backgroundCamera.depth) battleCamera.depth = backgroundCamera.depth + 1f;
            }
            battleCamera.enabled = active;
        }

        if (backgroundCamera != null)
        {
            if (active)
            {
                if (!bgSaved) { bgEnabled = backgroundCamera.enabled; bgMask = backgroundCamera.cullingMask; bgSaved = true; }
                backgroundCamera.cullingMask &= ~StageMask;
                if (disableBackgroundInBattle) backgroundCamera.enabled = false;
            }
            else if (bgSaved)
            {
                backgroundCamera.enabled = bgEnabled;
                backgroundCamera.cullingMask = bgMask & ~StageMask;
                bgSaved = false;
            }
        }

        HideStageFromOtherCameras();
        BattleActive = active;
    }

    // 명시 대상(backgroundCamera + maskOtherCameras)에서만 stageLayer 제외. 그 밖의 카메라는 건드리지 않는다.
    public void HideStageFromOtherCameras()
    {
        if (backgroundCamera != null && backgroundCamera != battleCamera) backgroundCamera.cullingMask &= ~StageMask;
        if (maskOtherCameras == null) return;
        for (int i = 0; i < maskOtherCameras.Length; i++)
            if (maskOtherCameras[i] != null && maskOtherCameras[i] != battleCamera) maskOtherCameras[i].cullingMask &= ~StageMask;
    }

    public Transform GetSpawn(bool player, int index)
    {
        if (player) return playerSpawn;
        if (enemySlots == null || index < 0 || index >= enemySlots.Length) return null;
        return enemySlots[index];
    }
}
