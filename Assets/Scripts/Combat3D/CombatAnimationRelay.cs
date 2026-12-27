using UnityEngine;

// Attack 클립의 AnimationEvent(함수명 AttackImpact)를 받는다. 시각 임팩트 신호만 올린다.
public class CombatAnimationRelay : MonoBehaviour
{
    public CombatActor3D actor;
    public void AttackImpact() { if (actor != null) actor.OnImpactEvent(); }
}
