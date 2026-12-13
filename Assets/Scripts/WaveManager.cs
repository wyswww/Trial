using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
// 管理菜单、多波战斗、强化选择和结算。
public class WaveManager : MonoBehaviour
{
    // 开赛资料：玩家、敌人模板、出生点。
    [SerializeField] private Health player;
    [SerializeField] private EnemyAI enemyPrefab;
    // 波次包含远程敌人时需要配置远程模板。
    [SerializeField] private EnemyAI rangedEnemyPrefab;
    [SerializeField] private Transform[] spawnPoints;
    // 刷怪配置：人数、随机半径、导航采样距离与尝试次数。
    [SerializeField, Min(0.1f)] private float spawnRadius = 7f;
    [SerializeField, Min(0.1f)] private float sampleDistance = 2f;
    // 每只敌人最多找多少次落点，不是敌人数量；找不到就明确显示刷怪失败。
    [SerializeField, Min(1)] private int attemptsPerEnemy = 20;
    // 存活点名册不重复登记，readonly 禁止更换册子但能增删名字。
    private readonly HashSet<EnemyAI> alive = new HashSet<EnemyAI>();
    // 入场期间不能提前判定清场胜利。
    private bool spawning;
    private enum Phase { Menu, Combat, Upgrade, Paused, Finished }
    private Phase phase = Phase.Menu;
    [System.Serializable]
    private class WaveDefinition
    {
        [Min(1)] public int melee = 3;
        [Min(0)] public int ranged;
        [Min(0f)] public float spawnInterval = 0.5f;
    }
    [SerializeField] private WaveDefinition[] waves = {
        new WaveDefinition { melee = 3, ranged = 0 },
        new WaveDefinition { melee = 3, ranged = 1 },
        new WaveDefinition { melee = 4, ranged = 2 }
    };
    private int waveIndex;
   
    private bool clearPending;
    private PlayerCombat playerCombat;
    private PlayerCCMovement playerMovement;
    private UpgradeMenu upgradeMenu;
    // 结算公告，null 代表尚未结束。
    private string result;
    // 比赛信号灯，外部只读。
    public bool IsPlaying { get; private set; }
    // 直接从点名册读取存活人数。
    public int AliveCount => alive.Count;
    

    // 检查配置、监听玩家死亡，然后进入菜单。
    private void Start()
    {
        Time.timeScale = 1f;
        if (player == null || enemyPrefab == null || waves == null || waves.Length == 0)
        {
            Finish("Configuration error: missing player, enemy, or waves.");
            return;
        }
        playerCombat = player.GetComponent<PlayerCombat>();
        playerMovement = player.GetComponent<PlayerCCMovement>();
        player.OnDeath.AddListener(OnPlayerDeath);
        if (player.IsDead) { OnPlayerDeath(); return; }
        SetPhase(Phase.Menu);
    }

    private void SetPhase(Phase next)
    {
        if (next == Phase.Combat && phase != Phase.Combat && playerCombat != null)
            playerCombat.BlockAttackFromUiClick();
        phase = next;
        IsPlaying = next == Phase.Combat;
        Time.timeScale = IsPlaying ? 1f : 0f;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        if (next == Phase.Upgrade)
        {
            if (upgradeMenu == null) upgradeMenu = UpgradeMenu.Create(ChooseUpgrade);
            upgradeMenu.Show(waveIndex + 1, waves.Length, player);
        }
        else if (upgradeMenu != null) upgradeMenu.Hide();
    }

    private void Update()
    {
        if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
        {
            if (phase == Phase.Combat) SetPhase(Phase.Paused);
            else if (phase == Phase.Paused) SetPhase(Phase.Combat);
        }
    }

   private void LateUpdate()
    {
        // Delay clearing until the end of the frame so player death takes precedence.
        if (!clearPending || phase != Phase.Combat) return;
        if (playerCombat != null && playerCombat.IsAttacking)
        {
            Debug.Log("等待攻击结束再判定清场");
      
            clearPending = true;
        }
       else clearPending = false;
        if (player == null || player.IsDead) { OnPlayerDeath(); return; }
        if (spawning || alive.Count != 0) return;
        foreach (Projectile projectile in FindObjectsByType<Projectile>(FindObjectsSortMode.None))
            Destroy(projectile.gameObject);
        if (waveIndex + 1 >= waves.Length) Finish("Victory!");
        else
        {
            if (playerCombat != null) playerCombat.CancelAttackForUpgrade();
            SetPhase(Phase.Upgrade);
        }
    }

    private void BeginWave()
    {
        if (phase != Phase.Menu && phase != Phase.Upgrade) return;
        SetPhase(Phase.Combat);
        StartCoroutine(SpawnWave());
    }

    private System.Collections.IEnumerator SpawnWave()
    {
        spawning = true;
        WaveDefinition wave = waves[waveIndex];
        int melee = Mathf.Max(0, wave.melee);
        int ranged = Mathf.Max(0, wave.ranged);
        if (ranged > 0 && rangedEnemyPrefab == null)
        {
            spawning = false;
            Finish("Configuration error: missing ranged enemy prefab.");
            yield break;
        }
        int count = melee + ranged;
        if (count == 0)
        {
            spawning = false;
            Finish("Configuration error: empty wave.");
            yield break;
        }
        for (int i = 0; i < count; i++)
        {
            if (phase == Phase.Finished) { spawning = false; yield break; }
            EnemyAI prefab = i < melee ? enemyPrefab : rangedEnemyPrefab;
            if (!TrySpawn(i, prefab))
            {
                spawning = false;
                Finish("Spawn failed. See Console for details.");
                yield break;
            }
            if (i + 1 < count && wave.spawnInterval > 0f)
                yield return new WaitForSeconds(wave.spawnInterval);
        }
        spawning = false;
        if (alive.Count == 0) clearPending = true;
    }

    // 找合法座位：可站导航地面、离玩家至少两单位、不挤占其他敌人。
    private bool TrySpawn(int index, EnemyAI selectedPrefab)
    {
        NavMeshAgent template = selectedPrefab.GetComponent<NavMeshAgent>();
        // 用敌人模板的导航类型和可走区域筛选。
        var filter = new NavMeshQueryFilter
        {
            agentTypeID = template.agentTypeID,
            // 只在该 Agent 允许行走的导航区域中寻找落点。
            areaMask = template.areaMask
        };
        // 分别记录被哪条规则拒绝，避免把位置拥挤误报成没有导航网格。
        int noNavMesh = 0;
        int tooCloseToPlayer = 0;
        int overlappingEnemy = 0;
        int agentNotBound = 0;
        for (int attempt = 0; attempt < attemptsPerEnemy; attempt++)
        {
            // 出生点轮流使用，无有效点则以管理器位置为中心。
            Transform point = spawnPoints != null && spawnPoints.Length > 0
                ? spawnPoints[index % spawnPoints.Length] : null;
            Vector3 candidate = point != null ? point.position : transform.position;
            // 先试指定点，失败再随机偏移；没有指定点则立即随机。
            if (point == null || attempt > 0)
            {
                Vector2 offset = Random.insideUnitCircle * spawnRadius;
                candidate += new Vector3(offset.x, 0f, offset.y);
            }
            // 找到附近导航地面，再检查到玩家的完整导航路径是否可达。
            if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, sampleDistance, filter))
            {
                noNavMesh++;
                continue;
            }
            NavMeshPath path = new NavMeshPath();
            if (!NavMesh.CalculatePath(hit.position, player.transform.position, filter, path) ||
                path.status != NavMeshPathStatus.PathComplete)
            {
                noNavMesh++;
                continue;
            }
            // 忽略玩家高度计算距离，防止贴脸出生。
            Vector3 playerGround = player.transform.position;
            playerGround.y = hit.position.y;
            if (Vector3.Distance(playerGround, hit.position) < 2f)
            {
                tooCloseToPlayer++;
                continue;
            }
            // 逐个查座位间距，避免敌人挤在一起。
            bool occupied = false;
            foreach (EnemyAI other in alive)
            {
                Vector3 separation = other.transform.position - hit.position;
                separation.y = 0f;
                if (separation.magnitude < template.radius * 2f + 0.1f)
                {
                    occupied = true;
                    break;
                }
            }
            if (occupied)
            {
                overlappingEnemy++;
                continue;
            }
            // SamplePosition gives the navigation surface, not the model's centre.
            // 地面位置加上模板导航高度偏移。
            Vector3 position = hit.position + Vector3.up * template.baseOffset;
            EnemyAI enemy = Instantiate(selectedPrefab, position, Quaternion.identity);
            NavMeshAgent agent = enemy.GetComponent<NavMeshAgent>();
            // 生成后复检导航，不可用则销毁并重试。
            if (!agent.enabled || !agent.isOnNavMesh)
            {
                agentNotBound++;
                Destroy(enemy.gameObject);
                continue;
            }
            // 先登记名单，再发目标和负责人引用。
            alive.Add(enemy);
            enemy.Initialize(player, this);
            return true;
        }
        Debug.LogError($"[WaveManager] 敌人 {index + 1}（{selectedPrefab.name}）在 {attemptsPerEnemy} 次尝试后仍无法生成。" +
            $"导航采样失败={noNavMesh}，离玩家太近={tooCloseToPlayer}，与敌人重叠={overlappingEnemy}，Agent 绑定失败={agentNotBound}。" +
            $"随机半径={spawnRadius}，采样距离={sampleDistance}，已生成={alive.Count}。", this);
        return false;
    }

    // 收到死亡电话先划掉名字，重复通知不会重复计数。
    public void NotifyEnemyDeath(EnemyAI enemy)
    {
        if (!alive.Remove(enemy)) return;
        // 入场完成且名单清空才判胜，玩家死亡则判负。
        if (IsPlaying && !spawning && alive.Count == 0)
            clearPending = true;
    }

    // 玩家死亡进入统一失败结算。
    private void OnPlayerDeath() => Finish("Defeat");

    // 终场哨只吹一次，停双方行动并显示结果。
    private void Finish(string message)
    {
        if (result != null) return;
        result = message;
        SetPhase(Phase.Finished);
        StopAllCoroutines();
        foreach (EnemyAI enemy in alive)
            if (enemy != null) enemy.StopCombat();
        if (player != null)
        {
            // 结局统一关闭输入、移动与战斗；禁用移动也会清理闪避无敌。
            var input = player.GetComponent<UnityEngine.InputSystem.PlayerInput>();
            if (input != null) input.DeactivateInput();
            var movement = player.GetComponent<PlayerCCMovement>();
            if (movement != null) movement.enabled = false;
            var combat = player.GetComponent<PlayerCombat>();
            if (combat != null) combat.enabled = false;
        }
        Debug.Log($"[WaveManager] {message}", this);
        // 暂停游戏时间，不等于关闭所有脚本回调。
        Time.timeScale = 0f;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    // 恢复时间后重新加载当前场景。
    public void Restart()
    {
        Time.timeScale = 1f;
        SceneManager.LoadScene(SceneManager.GetActiveScene().path);
    }

    private void ChooseUpgrade(int choice)
    {
        if (phase != Phase.Upgrade || player == null || player.IsDead) return;
        if (choice == 1 && player.CurrentHealth >= player.MaxHealth) return;
        if (choice == 0 && playerCombat != null) playerCombat.IncreaseAttackDamage(5);
        else if (choice == 1) player.Heal(30);
        else if (choice == 2 && playerCombat != null) playerCombat.ReduceSkillCooldown(0.15f);
        else return;
        waveIndex++;
        BeginWave();
    }

    private void OnGUI()
    {
        const float width = 460f;
        Rect box = new Rect((Screen.width - width) * 0.5f, (Screen.height - 260f) * 0.5f, width, 260f);
        if (phase == Phase.Combat || phase == Phase.Paused)
        {
            string hp = player != null ? $"HP {player.CurrentHealth}/{player.MaxHealth}" : "HP 0";
            GUI.Box(new Rect(16, 16, 310, 95), $"{hp}    Wave {waveIndex + 1}/{waves.Length}    Enemies {alive.Count}\n" +
                $"Skill: {(playerCombat != null ? playerCombat.SkillCooldownRemaining : 0f):0.0}s    Dodge: {(playerMovement != null ? playerMovement.DodgeCooldownRemaining : 0f):0.0}s\nEsc: Pause");
        }
        if (phase == Phase.Combat || phase == Phase.Upgrade) return;
        GUI.Box(box, phase == Phase.Menu ? "RELIC TRIAL" : phase == Phase.Upgrade ? "CHOOSE AN UPGRADE" : phase == Phase.Paused ? "PAUSED" : "GAME OVER");
        if (phase == Phase.Menu)
        {
            GUI.Label(new Rect(box.x + 30, box.y + 45, 400, 55), "WASD Move   |   Left Mouse Attack\nSpace Dodge   |   Q Skill   |   Esc Pause");
            if (GUI.Button(new Rect(box.x + 130, box.y + 140, 200, 45), "Start")) BeginWave();
        }
        else if (phase == Phase.Paused)
        {
            if (GUI.Button(new Rect(box.x + 130, box.y + 60, 200, 40), "Resume")) SetPhase(Phase.Combat);
            if (GUI.Button(new Rect(box.x + 130, box.y + 115, 200, 40), "Restart")) Restart();
            if (GUI.Button(new Rect(box.x + 130, box.y + 170, 200, 40), "Main menu")) Restart();
        }
        else
        {
            GUI.Label(new Rect(box.x + 30, box.y + 50, 400, 35), result ?? "");
            if (GUI.Button(new Rect(box.x + 130, box.y + 120, 200, 45), "Restart")) Restart();
        }
    }

    // 裁判离场取消死亡订阅。
    private void OnDestroy()
    {
        if (player != null) player.OnDeath.RemoveListener(OnPlayerDeath);
        if (upgradeMenu != null) Destroy(upgradeMenu.gameObject);
    }
}
