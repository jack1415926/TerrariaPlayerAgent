# 历史文档归档索引

本目录保留项目演进过程中的历史需求、技术审查、调研快照、阶段复盘，以及已整合进现行文档的旧版指南与早期验证流水账。

> **查阅原则**：本目录文件仅作历史追溯与经验参考，**不再随代码更新**。其中涉及的架构范围、命令用法或限制可能已被后续迭代推翻，请一律以现行活文档为准。

## 现行活文档入口

| 现行文档 | 职责 |
| --- | --- |
| [README](../../README.md) | 项目简介、核心能力总览与快速上手 |
| [开发规范](../../AGENTS.md) | 长期工程约束、架构不变量与决策权限 |
| [开发待办](../../TODO.md) | 当前待实机验证项、已知限制与后续立项边界 |
| [使用与运维指南](../guide.md) | 安装构建、联机/专服部署、LLM 配置与全部游戏内命令 |
| [当前技术设计](../technical-design.md) | 现行子系统架构、模块归属、通信协议与原生机制摘要 |
| [测试、验收与排错](../testing.md) | 离线自检命令、当前联机验收清单与日志排错 |
| [验证记录](../validation.md) | 当前交付状态、近期主干回归与实机基线摘要 |

## 归档清单

### 1. 已整合进现行文档的旧版指南
- [agent-setup.md](agent-setup.md) — 旧版安装与 Agent 运行说明（停留在 14.1P）→ 已并入 [guide.md](../guide.md)
- [multiplayer-probe.md](multiplayer-probe.md) — 旧版多人命令与协议文档（停留在 14.1P）→ 用户命令并入 [guide.md](../guide.md)，协议规范并入 [technical-design.md](../technical-design.md)
- [acceptance-checklist.md](acceptance-checklist.md) — 旧版集中实测清单（停留在第十五批）→ 已去重并入 [testing.md](../testing.md)
- [debugging.md](debugging.md) — 旧版构建与调试速查 → 已并入 [testing.md](../testing.md)
- [game-mechanics.md](game-mechanics.md) — 早期游戏机制笔记（含过时的武器范围说明）→ 仍有效的原生机制结论已吸收进 [technical-design.md](../technical-design.md)

### 2. 早期验证流水账
- [大师模式早期验收记录](validation-master-2027-01-01.md) — 困难模式推进前的战斗、旧事件标准和取证记录。
- [集中修复前验证记录](validation-before-repairs-2026-12-27.md) — 14 至 18.1P 离线明细、两轮隔离实机覆盖矩阵与修复前问题快照。
- [validation-history-2026-10-to-12.md](validation-history-2026-10-to-12.md) — 从 `docs/validation.md` 拆出的 2026-10 至 2026-12-21 早期实机、集中修复与历史回归明细 → 当前状态见 [validation.md](../validation.md)
- [milestone-acceptance.md](milestone-acceptance.md) — 2026-10-22 单人原型与 0.1.x 阶段验收报告

### 3. 历史需求与阶段规划
- [requirements-overall.md](requirements-overall.md) — 项目总体需求规格草案（长期愿景：从开荒合作推进至月亮领主）
- [requirements-v1.0.md](requirements-v1.0.md) — V1.0 阶段需求规格（单真人地表成长基线）
- [requirements-v0.1.md](requirements-v0.1.md) — V0.1 早期需求与 2026-10-20 P0 源码预研
- [v1-growth-design.md](v1-growth-design.md) — V1.0 资源成长与原生制作/存档早期调查
- [roadmap-2026-12-12.md](roadmap-2026-12-12.md) — 2026-12-12 起的阶段开发路线（历史更新至第 7–10 批）

### 4. 历史审查、调研与复盘
- [gameplay-review-2026-12-12.md](gameplay-review-2026-12-12.md) — 2026-12-12 玩法与玩家体验审查
- [technical-review-2026-12-12.md](technical-review-2026-12-12.md) — 2026-12-12 独立技术审查
- [review-fixes.md](review-fixes.md) — 2026-12-12 / 12-14 基础架构审查修复与回归记录
- [movement-navigation-review.md](movement-navigation-review.md) — 第七批原生运动与局部寻路专项审查
- [open-source-research.md](open-source-research.md) — 开源项目对比调研（TerraBlind / TerraGuardians / AICompanion 等）
- [development-experience.md](development-experience.md) — 早期阶段反思、实机复盘与上下文用量观察
