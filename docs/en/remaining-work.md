[← Documentation index](./README.md)

# Remaining work

The single list of everything still open in the Trading Hub project: the canonical C# app (`memoshi`), its validation, release, upstream maintenance and the Rust/Swift ports. Verified results live in the [validation dashboard](./TRANSLATION_STATUS.md); checks that need accounts, networks or hardware are detailed in the [external acceptance checklist](./external-acceptance.md). This page says what is left, why, and what would close it.

**Snapshot (2026-12-18, end of day):** `memoshi` has the review fixes (#30, `5043d93`) and the [remaining-work round](./TRANSLATION_STATUS.md#remaining-work-round--2026-12-18) (#31). That round closed every engineering item the previous list held that needed no account, hardware or owner decision. Upstream (`ralphtradesz/trading-hub`) has **0 pending commits** since the reviewed `1d5a774`. The fork survey was refreshed. Both ports are paused.

Priorities: **P0** blocks safe use of the current code, **P1** should come next, **P2** is improvement or deferred work.

## 1. Decisions needed from the owner

| # | Decision | Context | Options |
|---|---|---|---|
| D11 | Install procedure | The 2026-12-10 install of `f69324c` replaced the app without the byte-verified rollback copy earlier installs took. The installer writes no user data, and none was lost. | Keep the backup step for every install (the convention, followed again for the 2026-12-18 install), or only for order-path releases. |
| D12 | Upstream feature requests | Upstream issue #2 asks for Rithmic R\|Trader Pro plugin mode, Bookmap-style heatmap and trade bubbles, full MBO, and historical L2/MBO replay and backtesting. Upstream issue #3 is a data vendor (AssetFeed) offering a social-mentions indicator. | Out of scope unless selected. MBO and historical depth need a provider that serves them (Rithmic MBO, Databento MBO). |
| D13 | New fork work | The [2026-12-18 fork survey](../research/fork-feature-report.md#fork-survey-refresh--2026-12-18) found 49 new KVP commits and 9 new PANASV commits. Ranked candidates: risk-based sizing and limit ladder; Gate.io and Kraken public feeds; order-split detector and whale micro-flow; a watch-only toggle; selected rendering ideas. | Select any to adopt through a reviewed branch. KVP's REST broker family, storage-format refactor and branding are not candidates. |
| D14 | Longbridge candle window | Longbridge serves minute history for 3 years (accounts under HKD 80,000) or 8 years, which the app cannot know. Closed months older than that may be cached as empty. | Declare a 3-year `IKlineWindow` (may hide history an 8-year account could load), or leave it (current). |
| D15 | Sweep-study line breaks | "Line break continue/reverse" in the sweep studies depends on the original author's intent. | Ask the author, or keep the current behaviour. |

Decided and closed: D1–D6 and D10 (2026-11-19), D4's bound fixed in #30.

## 2. Ship and observe (P0/P1)

1. **P0 — disk.** This Mac had 1–21 GB free on 2026-12-18, mostly taken by other projects; the full local suite needs about 4 GB. Free space before long local runs, recording or installs.
2. **P1 — first real sessions on the new build:**
   - Chart alerts now check a bar that closed in the same tick as a history rebuild, at most 64 closes per rebuild.
   - Removing an indicator updates alerts parked for other instruments.
   - Candle refreshes keep cached bars that a re-anchored fresh bar does not overlap.
   - Library studies read the chart's candles instead of a private copy.
3. **P1 — CPU and memory.** After the 2026-12-18 install the app settled at 31–37 % of one core and ~365 MB in its first 3 minutes with the restored workspace. Earlier it was observed at about one busy core and ~7 GB with a live footprint chart on 757,020 bars. Compare the two with that chart open.

## 3. C# app: engineering follow-ups

| P | Area | Item |
|---|---|---|
| P1 | Order path (Rithmic) | A contract's position counts as known only once Rithmic reports it, and orders on it wait for that report (`WaitForNativeReplayAsync`). The fake now reports every contract it knows. Whether real Rithmic reports a contract the account has not traded that day is unverified ([INFERENCE] from public client libraries: the PnL snapshot lists instruments with positions or activity). If it does not, the first order on such a contract would wait until a report arrives. Verify on Rithmic paper (section 5) before changing the real-money path. |
| P2 | Order path | Simulated/replay accounts and the live strategy runner still write durable state on the UI thread (~70–90 ms per order); moving it off needs a strategy-execution redesign (deliberate earlier decision). |
| P2 | Data | Legacy caches holding only sparse finer bars cannot be told apart from real hourly bars (rare; refetch on demand). |
| P2 | Data | `AggregateFeed` does not pass its parts' `IKlineWindow` through. |
| P2 | UI | Derivatives, tape and flow panels still poll `LiquidationGeneration` on UI timers; `DerivativesData.LiquidationsChanged` now exists if they should react sooner. |
| P2 | Studies | Two exact duplicates left: the colour-alpha helper (`StudyPalette.A`, `FlowFormat.Alpha`, public `OptionsStudyBase.A`) and four identical "Display only: hides drawings…" description strings. Merging touches public API or approved text. |
| P2 | KVS | The Windows directory watcher for edited copies has not run on Windows hands-on. |

## 4. Tests and CI

| P | Item |
|---|---|
| P1 | `macos-runner-retry.yml` re-runs a macOS job that GitHub never placed on a runner ("not acquired by Runner of type hosted"), once. Confirm it fires the first time that happens. |
| P1 | Flakes still on watch: `LocalApiSettingsTests.A_port_change…` (1 failure on record, not reproducible in 700 stress runs; keep the assertion message if it recurs); the Windows `vstest` testhost-connect timeout (once, x64); the macOS safety-scene Tradovate fixture (diagnostics added; confirm it stays green). |

## 5. External acceptance (needs accounts, network, hardware or presence)

Details and procedures: [External acceptance checklist](./external-acceptance.md). None of these is needed to use the app in simulation; each closes a gap the dashboard lists as unverified.

| Area | Checks |
|---|---|
| Broker demo/testnet | Binance USDⓈ-M demo ([plan](./binance-demo-session.md)), including dragging a partly filled website order; Bybit demo/testnet; Tradovate demo with opt-in exchange-side OCO ([checklist](./native-protection-demo-checklist.md)) and the unreported-amendment bound; Rithmic/AMP paper: the close-ahead refusal on one contract with another contract unaffected, and **the first order on a contract not traded that day** (section 3); IB 60-minute bars (pacing, session-aligned hours) and market data. |
| Accounts and sign-ins | Real Claude Code and Codex requests; TradingView research sign-in; Longbridge OAuth; webhook and Telegram alerts; options-data and ETF-flow connections with your keys. |
| Network | Deribit and Polymarket from an unrestricted network; a real Hyperliquid candle request beyond its 5,000-candle window. |
| Hardware and presence | Sleep/lid/wake while connected; sustained load and heat; physical power loss; a real Intel Mac; hands-on Windows 10/11 (installer, Credential Manager, tray, DPI, brokerage, the rename retry, the IPv6 port probe, the KVS directory watcher). |
| Packaged app lifecycle | Native tray hide/reopen and automatic language restart on a freshly packaged build (isolated runs disable the tray by design); position-bearing Quit on the installed build. |
| Extensions | Any additional third-party strategy or indicator needs its own selected source/version and isolated replay. |
| Translations | Native-speaker review of the machine-translated Spanish and Simplified Chinese text (10,532 entries each), especially the 63 texts added by #22. |

## 6. Release and distribution (deferred by choice)

| Item | State |
|---|---|
| Rebrand (name different from KVP's) | Planned later; `Product.Name` holds the display name, storage identities must stay. |
| Developer ID signing, notarization, public release artifacts | Deferred; builds are ad-hoc signed for personal use. |
| Windows beyond CI | Deferred; CI builds, tests, packages, installs and launches x64 and ARM64. |
| Real-money certification | Never implied by any gate; real accounts stay behind REAL confirmations, per-connection permissions and caps. |

## 7. Upstream and forks

| Item | State |
|---|---|
| Upstream monitor | Tracker issue #2 open, 0 pending commits (checked 2026-12-18). Incorporate future upstream changes through a sync branch and reviewed PR per [Upstream synchronization](./upstream-sync.md). |
| Upstream issues | #2 (feature request) and #3 (vendor indicator offer); see D12. |
| Fork survey | Refreshed 2026-12-18 (58 forks; new work in KVP and PANASV only); see D13. |

## 8. Rust and Swift ports (paused; resume only on explicit instruction)

Both worktrees are untouched by C# work and contain their own agents' uncommitted changes (Rust 51 status entries including untracked M0 characterization work, Swift 8). Each must deliberately adopt an exact reviewed `memoshi` SHA before continuing; C# Windows credential, tray, power and CLI APIs are not portable implementations.

| Port | Where it stopped | Next step per its own plan |
|---|---|---|
| Rust (`rust_port`, last commit 2026-10-23) | M0 incomplete: P1 verified; core-only P2 blocked (exports mismatch on a nested HTTP exception; deadline-contract correction unbuilt); GPUI production gate and macOS 12 runtime blocked; M1–M9 not started. See `plans/README.md` in the worktree. | Restore launch disk reserve, build and verify the deadline amendment, compare two new exports, finish P2 regression, then request P3. |
| Swift (`swift_port`, last commit 2026-10-19) | Implementation paused after a manual preview; all 778 production-native rows and 27 correction scenarios open; native GUI startup and offline-research fixes authored, unverified. See `plans/STATUS.md` in the worktree. | Verify the AppKit entry and recorder fixes, rerun the full native smoke. |
