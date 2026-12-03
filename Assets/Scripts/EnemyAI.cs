using UnityEngine;
using UnityEngine.AI;

[DisallowMultipleComponent]
[RequireComponent(typeof(Health), typeof(NavMeshAgent))]
// 每只敌人的行动手册：裁判指定目标，导航司机负责追击，近身后定时攻击。
public class EnemyAI : MonoBehaviour
{
    // 战斗四件套：攻击距离、攻击间隔、前摇、后摇；实际配置以 Inspector 保存的值为准。
    [SerializeField, Min(0.1f)] private float attackRange = 1.5f;
    [SerializeField, Min(0.01f)] private float attackInterval = 1f;
    [SerializeField] private Animator enemyAnimator;
    [SerializeField] private AnimationClip attackClip;
    // 攻击开始后，等待多久才造成伤害
    [SerializeField, Min(0f)] private float attackDelay = 0.3f;
    // 攻击出手后的硬直恢复时间
    [SerializeField, Min(0f)] private float recoveryDuration = 0.4f;
    // 环境遮挡层（默认 Environment），用于近战/远程视线检测
    [SerializeField] private LayerMask obstacleLayers;
    [SerializeField] private GameObject attackWarning;
    [SerializeField, Min(1)] private int attackDamage = 10;

    protected enum EnemyState
    {
        Chase,     // 追击
        Windup,    // 攻击前摇
        Attack,    // 攻击
        Recovery,  // 攻击后恢复
        Dead       // 死亡
    }

    private EnemyState currentState;
    // 当前状态剩余倒计时（受 Time.timeScale 影响，暂停时自动冻结）
    private float stateTimer;

    protected Health health;
    
    protected Health player;
    private NavMeshAgent agent;
    protected WaveManager owner;
    // 攻击闹钟：保存下一次允许攻击的时间点，不是剩余秒数。
    private float nextAttackTime;
    // 永久停战开关：打开后不会自行恢复战斗。
    private bool stopped;

    private static readonly int SpeedHash = Animator.StringToHash("Speed");
    private static readonly int AttackHash = Animator.StringToHash("Attack");

    // 出生先找齐组件并订阅死亡通知；导航停车距离略小于攻击距离，确保走进攻击范围。
    protected virtual void Awake()
    {
        currentState = EnemyState.Chase;
        if (obstacleLayers.value == 0)
        {
            obstacleLayers = LayerMask.GetMask("Environment");
        }
        if (enemyAnimator == null)
        {
            enemyAnimator = GetComponentInChildren<Animator>();
        }
        health = GetComponent<Health>();
        agent = GetComponent<NavMeshAgent>();
        health.OnDeath.AddListener(Die);
        agent.stoppingDistance = Mathf.Max(0f, attackRange - 0.1f);
        SetAttackWarningActive(false);
    }

    // Only the spawning manager supplies scene references.
    // 裁判发任务卡：记住攻击谁、归谁管。保存的是引用，不会复制玩家；此方法需要主动调用。
    public void Initialize(Health target, WaveManager manager)
    {
        player = target;
        owner = manager;
        // 例如现在 10 秒、间隔 1 秒，首次攻击最早在 11 秒；这里只记时间，不会阻塞等待。
        nextAttackTime = Time.time + attackInterval;
    }

    // 每帧依次过门禁：能行动吗？目标在吗？导航可用吗？然后决定追还是打。
    private void Update()
    {
        if (Time.timeScale <= 0f || stopped || health.IsDead)
        {
            return;
        }
        // 比赛结束或目标消失，就让导航司机刹车。
        if (player == null || player.IsDead || owner == null || !owner.IsPlaying)
        {
            StopAgent();
            return;
        }
        if (!agent.enabled || !agent.isOnNavMesh)
        {
            return;
        }
        // Character origins can be at different heights. Compare feet on the ground plane.
        // 像俯视地图一样只比较水平距离，忽略模型中心的高度差。
        Vector3 delta = player.transform.position - transform.position;
        delta.y = 0f;
        bool inRange = delta.sqrMagnitude <= attackRange * attackRange;

        switch (currentState)
        {
            case EnemyState.Chase:
                if (!inRange || !CanAttackTarget())
                {
                    agent.isStopped = false;
                    agent.SetDestination(player.transform.position);
                    UpdateAnimatorSpeed();
                    break;
                }

                // 近身后先刹车，再面对玩家；冷却未到则等待。
                StopAgent();
                if (delta.sqrMagnitude > 0.001f)
                {
                    transform.rotation = Quaternion.LookRotation(delta);
                }
                if (Time.time < nextAttackTime)
                {
                    break;
                }

                nextAttackTime = Time.time + attackInterval;
                if (enemyAnimator != null)
                {
                    enemyAnimator.SetTrigger(AttackHash);
                }

                if (attackDelay <= 0f)
                {
                    ExecuteAttackIfValid(inRange);
                    EnterRecovery();
                }
                else
                {
                    currentState = EnemyState.Windup;
                    stateTimer = attackDelay;
                    SetAttackWarningActive(true);
                }
                break;

            case EnemyState.Windup:
                StopAgent();
                stateTimer -= Time.deltaTime;
                if (stateTimer <= 0f)
                {
                    SetAttackWarningActive(false);
                    currentState = EnemyState.Attack;
                    ExecuteAttackIfValid(inRange);
                    EnterRecovery();
                }
                break;

            case EnemyState.Recovery:
                StopAgent();
                stateTimer -= Time.deltaTime;
                if (stateTimer <= 0f)
                {
                    currentState = EnemyState.Chase;
                }
                break;

            case EnemyState.Attack:
            case EnemyState.Dead:
                StopAgent();
                break;
        }
    }

    // 出手瞬间再次校验：目标仍存活、仍在射程内且无墙体遮挡才造成伤害或发射。
    private void ExecuteAttackIfValid(bool inRange)
    {
        if (player != null && !player.IsDead && inRange && HasLineOfSight())
        {
            PerformAttack();
        }
    }

    private void EnterRecovery()
    {
        currentState = EnemyState.Recovery;
        stateTimer = recoveryDuration;
    }

    // 视线遮挡检测：从胸口高度发射线段，检查是否被 Environment 层墙体阻挡。
    protected bool HasLineOfSight()
    {
        Vector3 origin = transform.position + Vector3.up * 0.8f;
        Vector3 target = player.transform.position + Vector3.up * 0.8f;
        return !Physics.Linecast(origin, target, obstacleLayers, QueryTriggerInteraction.Ignore);
    }

    protected virtual bool CanAttackTarget() => HasLineOfSight();

    private void SetAttackWarningActive(bool active)
    {
        if (attackWarning != null)
        {
            attackWarning.SetActive(active);
        }
    }

    // 可被子类替换的攻击入口：近战默认直接扣血，远程子类改为生成投射物。
    protected virtual void PerformAttack() => player.TakeDamage(attackDamage);

    // 临时刹车：停止导航、清空路线和速度，但没有永久禁止战斗。
    private void StopAgent()
    {
        if (agent.enabled && agent.isOnNavMesh)
        {
            agent.isStopped = true;
            agent.ResetPath();
            agent.velocity = Vector3.zero;
        }
        UpdateAnimatorSpeed();
    }

    // 同步导航移动速度到动画控制器，驱动待机/跑步切换。
    private void UpdateAnimatorSpeed()
    {
        if (enemyAnimator == null)
        {
            return;
        }
        float speed = agent.enabled && !agent.isStopped ? agent.velocity.magnitude : 0f;
        enemyAnimator.SetFloat(SpeedHash, speed);
    }

    // 永久收工：设置停战标记，阻止后续帧继续追击或攻击。
    public void StopCombat()
    {
        stopped = true;
        stateTimer = 0f;
        StopAgent();
        SetAttackWarningActive(false);
    }

    // 死亡善后：停战、关导航和碰撞、向裁判报备；整个物体由 Health 负责销毁。
    private void Die()
    {
        currentState = EnemyState.Dead;
        StopCombat();
        agent.enabled = false;
        foreach (Collider hitbox in GetComponentsInChildren<Collider>(true))
            hitbox.enabled = false;
        if (owner != null) owner.NotifyEnemyDeath(this);
        enabled = false;
    }

    // 离场时取消死亡通知订阅，交还通知登记卡。
    private void OnDestroy()
    {
        if (health != null) health.OnDeath.RemoveListener(Die);
    }
}
