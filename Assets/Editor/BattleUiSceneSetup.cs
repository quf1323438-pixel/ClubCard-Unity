#if UNITY_EDITOR
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

// 새 전투 UI 전체 설치 책임. 전투 데이터/기존 손패를 재생성하지 않는다.
// 대표가 열린 씬에서 실행하고 확인 후 저장한다. 개별 HUD/무대 빌더의 생성 책임을 함께 호출한다.
public static class BattleUiSceneSetup
{
    [MenuItem("Tools/Combat/Build Theater Battle UI")]
    public static void Build()
    {
        if (Application.isPlaying) throw new System.Exception("Stop Play first.");
        BattleStageSetup.Build();
        BattleHudSetup.Build();
        var stage = Object.FindAnyObjectByType<StageManager>(FindObjectsInactive.Include);
        var root = stage.battleView.transform;
        var hand = root.Find("HandArea") as RectTransform;
        if (hand != null)
        {
            Undo.RecordObject(hand, "Integrate Theater Battle UI");
            hand.anchoredPosition = new Vector2(0, -390);
            hand.localScale = Vector3.one * 0.75f;
            hand.SetAsLastSibling();
        }
        var hint = root.Find("DragHint");
        if (hint != null) { Undo.RecordObject(hint.gameObject, "Hide old hint"); hint.gameObject.SetActive(false); }
        var hud = Object.FindAnyObjectByType<BattleHudView>(FindObjectsInactive.Include);
        if (hud != null)
        {
            hud.stage = Object.FindAnyObjectByType<BattleStageView>(FindObjectsInactive.Include);
            hud.stage.stageArtOffsetY = 220;
            hud.stage.playerBody.sizeDelta = new Vector2(360, 320);
            hud.stage.ApplyArt();
            hud.stage.plateGroup.blocksRaycasts = true;
            hud.stage.plateGroup.interactable = true;
            foreach (var actor in hud.stage.plateLayer.GetComponentsInChildren<BattleActorView>(true))
            {
                actor.hud = hud;
                if (actor.statusText != null) actor.statusText.raycastTarget = true;
            }
            hud.transform.SetAsLastSibling();
        }
        stage.turns.ui.resultPanel.transform.SetAsLastSibling();
        EditorSceneManager.MarkSceneDirty(stage.gameObject.scene);
    }
}
#endif
