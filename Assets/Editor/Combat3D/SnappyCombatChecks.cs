using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

// Play-only integration probe; fixtures are discarded when Play stops.
public static class SnappyCombatChecks
{
    public static async Task<string> Run(int job, string cardId)
    {
        await CompositionSpotlightChecks.NewBattle(job);
        var front=UnityEngine.Object.FindAnyObjectByType<FrontendController>(); if(front!=null) front.root.SetActive(false);
        var d=UnityEngine.Object.FindAnyObjectByType<CombatPresentationDirector>();
        d.battle.Mana=8; foreach(var enemy in d.battle.enemies.OfType<BattleMonster>()) enemy.health=enemy.maxHealth=200;
        d.GiveTestCard(cardId); await Task.Delay(150); int n=d.CommitCount;
        string result=d.PlayRepresentativeAttack(cardId);
        if(!result.StartsWith("OK")) throw new Exception(result);
        await StageLightingChecks.Wait(()=>d.CommitCount>n,"commit");
        var a=d.world.PlayerActor();
        if(!a.PosePaused) throw new Exception("attacker plays through contact");
        float t=a.Animator.GetCurrentAnimatorStateInfo(0).normalizedTime;
        float expected=a.MotionProfile.SafeImpact / a.Animator.GetCurrentAnimatorClipInfo(0)[0].clip.length;
        if(Mathf.Abs(t-expected)>.025f) throw new Exception("Wrong authored contact: "+t+" expected "+expected);
        float approach=a.Offset.magnitude;
        if(approach>d.maxCloseupApproach+d.contactLunge+.02f) throw new Exception("Actor approached target too far: "+approach);
        // Repeated impacts must not unfreeze the actor (e.g. a two-hit monster attack).
        a.HoldContactPose(false);
        if (a.Animator.speed != 0f) throw new Exception("Repeated contact unpaused animator");
        await Task.Delay(140);
        if(!a.PosePaused || Mathf.Abs(t-a.Animator.GetCurrentAnimatorStateInfo(0).normalizedTime)>.002f) throw new Exception("contact pose drift");
        await StageLightingChecks.Wait(()=>!d.IsBusy,"recovered");
        bool clean=true;d.world.ForEachActor(x=>{if(x.PosePaused || (x.Animator!=null && x.Animator.speed!=1)) clean=false;});
        if(!clean || d.CommitCount!=n+1 || Time.timeScale!=1 || d.HasPendingCard || Vector3.Distance(d.world.Camera.transform.position,d.world.BaseWorldPosition)>.001f) throw new Exception("recovery failure");
        return "PASS contact frozen immediately; authored contact correct, limited approach, pose stable 140ms; exactly one commit; all animators, camera and time restored. "+d.CheckTimelineOrder();
    }
}
