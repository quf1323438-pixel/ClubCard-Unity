using UnityEngine;
// Cosmetic companion only. Damage and the one-hound limit remain in ArcherCardEffects.
public class HoundCompanionView : MonoBehaviour
{
 public CombatWorldView world;
 public GameObject prefab;
 public CardEffectResolver effects;
 public Vector3 offset=new Vector3(-.65f,0,-.4f);
 public float yaw=90;
 public float attackDuration=1.6667f;
 public bool driven;
 public GameObject Model { get { return model; } }
 public Animator Animation { get { return animator; } }
 public Vector3 VisualOffset;
 public void RestorePose() { if(effects!=null)serial=effects.archerEffects.attackSerial; driven=false;VisualOffset=Vector3.zero;idleAt=0;if(animator!=null){animator.speed=1;animator.Play("Idle",0,0);} }
 GameObject model;Animator animator;int serial;float idleAt;
 void LateUpdate(){

  var player=world!=null?world.PlayerActor():null;
  bool visible=player!=null&&world.hand.SelectedJob==CharacterClass.Archer&&effects!=null&&!effects.StageEnded&&effects.context.Health>0&&effects.archerEffects.companionCount>0;
  if(prefab==null)visible=false;
  if(!visible){if(model!=null)model.SetActive(false);return;}
  if(model==null){model=Instantiate(prefab);model.name="SummonedHound";animator=model.GetComponentInChildren<Animator>();serial=effects.archerEffects.attackSerial;}
  foreach(var t in model.GetComponentsInChildren<Transform>(true))t.gameObject.layer=player.GetComponentInChildren<Renderer>().gameObject.layer;
  model.SetActive(true);model.transform.position=player.Home+offset+VisualOffset;model.transform.rotation=Quaternion.Euler(0,yaw,0);
  if(!driven&&animator!=null&&effects.archerEffects.attackSerial!=serial){serial=effects.archerEffects.attackSerial;animator.Play("Attack",0,0);idleAt=Time.unscaledTime+attackDuration;}
  if(animator!=null&&idleAt>0&&Time.unscaledTime>=idleAt){idleAt=0;animator.CrossFadeInFixedTime("Idle",.08f);}
 }
 void OnDisable(){RestorePose();if(model!=null)model.SetActive(false);}
 void OnDestroy(){if(model!=null)Destroy(model);}
}
