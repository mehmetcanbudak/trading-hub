[← Documentation index](./README.md)

# Remaining work

The single list of everything still open in the Trading Hub project: the canonical C# app (`memoshi`), its validation, release, upstream maintenance and the Rust/Swift ports. Verified results live in the [validation dashboard](./TRANSLATION_STATUS.md); checks that need accounts, networks or hardware are detailed in the [external acceptance checklist](./external-acceptance.md). This page says what is left, why, and what would close it.

**Snapshot (2026-12-25):** the [second remaining-work round](./TRANSLATION_STATUS.md#second-remaining-work-round--2026-12-25) closed the engineering items left by the [first](./TRANSLATION_STATUS.md#remaining-work-round--2026-12-18) (#31). What remains needs an owner decision, an account, a network, hardware or time in use. Upstream (`ralphtradesz/trading-hub`) has **0 pending commits** since the reviewed `1d5a774`. Both ports are paused.

Priorities: **P0** blocks safe use of the current code, **P1** should come next, **P2** is improvement or deferred work.

## 1. Decisions needed from the owner

| # | Decision | Context | Options |
|---|---|---|---|
| D12 | Upstream feature requests | Upstream issue #2 asks for Rithmic R\|Trader Pro plugin mode, Bookmap-style heatmap and trade bubbles, full MBO, and historical L2/MBO replay and backtesting. Upstream issue #3 is a data vendor (AssetFeed) offering a social-mentions indicator. | Out of scope unless selected. MBO and historical depth need a provider that serves them (Rithmic MBO, Databento MBO). |
| D13 | New fork work | The [2026-12-18 fork survey](../research/fork-feature-report.md#fork-survey-refresh--2026-12-18) found 49 new KVP commits and 9 new PANASV commits. Ranked candidates: risk-based sizing and limit ladder; Gate.io and Kraken public feeds; order-split detector and whale micro-flow; a watch-only toggle; selected rendering ideas. | Select any to adopt through a reviewed branch. KVP's REST broker family, storage-format refactor and branding are not candidates. |

Decided and closed: D1–D6 and D10 (2026-11-19), D4's bound fixed in #30. Closed on 2026-12-25 with the conservative option, reopen any of them if you prefer the other:

- **D11, install procedure:** `build-app.sh --install` now always takes the compared rollback copy itself and refuses to replace a running app.
- **D14, Longbridge candle window:** left undeclared. A 3-year window would hide history from accounts that may load 8 years.
- **D15, sweep-study line breaks:** current behaviour kept; only the original author could say whether another was meant.

## 2. Ship and observe (P0/P1)

1. **P0 — disk.** This Mac had 4–9 GB free on 2026-12-25 (1–21 GB on 2026-12-18), mostly taken by other projects; the full local suite needs about 4 GB. Free space before long local runs, recording or installs.
2. **P1 — first real sessions on the new build:**
   - Chart alerts now check a bar that closed in the same tick as a history rebuild, at most 64 closes per rebuild.
   - Removing an indicator updates alerts parked for other instruments.
   - Candle refreshes keep cached bars that a re-anchored fresh bar does not overlap.
   - Library studies read the chart's candles instead of a private copy.
   - Simulated orders no longer wait for the drive; a power cut may lose the ownership records of the running simulator session, which nothing reads later. The simulated fill history is still flushed.
   - A Rithmic entry is refused after 30 s when Rithmic does not report the contract's position.
3. **P1 — CPU and memory.** With the restored workspace the app settled at 31–37 % of one core and ~365 MB in its first 3 minutes after the 2026-12-18 install, and at 19 % and ~325 MB after the 2026-12-25 install. Earlier it was observed at about one busy core and ~7 GB with a live footprint chart on 757,020 bars. Compare the two with that chart open.

## 3. C# app: engineering follow-ups

| P | Area | Item |
|---|---|---|
| P1 | Order path (Rithmic) | Whether real Rithmic reports a contract the account has not traded that day is unverified ([INFERENCE] from public client libraries: the PnL snapshot lists instruments with positions or activity). If it does not, the first entry on such a contract is refused after 30 s with a visible reason, so that contract could not be entered from the app. Verify on Rithmic paper (section 5); only then may a completed snapshot without the contract be treated as flat. |
| P2 | Order path | The live strategy runner places orders on the UI thread. On a real account each order journals durably there (about 50–100 ms); moving it off needs a strategy-execution redesign (deliberate earlier decision). Simulated orders no longer pay for drive flushes. |
| P2 | KVS | The Windows directory watcher for edited copies has not run on Windows hands-on. |

Closed without a code change:

- **Sparse finer bars in old hourly caches:** the daily refresh of a cached month already replaces every such bar the provider still serves (`SparseFinerBarsStoredAsHourlyAreReplacedByTheNextRefresh`).
- **Liquidation panels on UI timers:** kept. They compare one counter per tick, which also merges bursts of events; subscribing to `LiquidationsChanged` would need its own thread hop and burst limit to do the same.

## 4. Tests and CI

| P | Item |
|---|---|
| P1 | Flakes still on watch: `LocalApiSettingsTests.A_port_change…` (1 failure on record, not reproducible in 700 stress runs; keep the assertion message if it recurs); the Windows `vstest` testhost-connect timeout (once, x64); the macOS safety-scene Tradovate fixture (diagnostics added; confirm it stays green). |

## 5. External acceptance (needs accounts, network, hardware or presence)

Details and procedures: [External acceptance checklist](./external-acceptance.md). None of these is needed to use the app in simulation; each closes a gap the dashboard lists as unverified.

| Area | Checks |
|---|---|
| Broker demo/testnet | Binance USDⓈ-M demo ([plan](./binance-demo-session.md)), including dragging a partly filled website order; Bybit demo/testnet; Tradovate demo with opt-in exchange-side OCO ([checklist](./native-protection-demo-checklist.md)) and the unreported-amendment bound; Rithmic/AMP paper: the close-ahead refusal on one contract with another contract unaffected, and **the first order on a contract not traded that day** (sent, or refused after 30 s; section 3); IB 60-minute bars (pacing, session-aligned hours) and market data. |
| Accounts and sign-ins | Real Claude Code and Codex requests; TradingView research sign-in; Longbridge OAuth; webhook and Telegram alerts; options-data and ETF-flow connections with your keys. |
| Network | Deribit and Polymarket from an unrestricted network; a real Hyperliquid candle request beyond its 5,000-candle window. |
| Hardware and presence | Sleep/lid/wake while connected; sustained load and heat; physical power loss; a real Intel Mac; hands-on Windows 10/11 (installer, Credential Manager, tray, DPI, brokerage, the rename retry, the IPv6 port probe, the KVS directory watcher). |
| Packaged app lifecycle | Native tray hide/reopen and automatic language restart on a freshly packaged build (isolated runs disable the tray by design); position-bearing Quit on the installed build. |
| Extensions | Any additional third-party strategy or indicator needs its own selected source/version and isolated replay. |
| Translations | Native-speaker review of the machine-translated Spanish and Simplified Chinese text (10,534 entries each), especially the 63 texts added by #22. |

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
| Upstream monitor | Tracker issue #2 open, 0 pending commits (checked 2026-12-25). Incorporate future upstream changes through a sync branch and reviewed PR per [Upstream synchronization](./upstream-sync.md). |
| Upstream issues | #2 (feature request) and #3 (vendor indicator offer); see D12. |
| Fork survey | Refreshed 2026-12-18 (58 forks; new work in KVP and PANASV only); see D13. |

## 8. Rust and Swift ports (paused; resume only on explicit instruction)

Both worktrees are untouched by C# work and contain their own agents' uncommitted changes (Rust 51 status entries including untracked M0 characterization work, Swift 8). Each must deliberately adopt an exact reviewed `memoshi` SHA before continuing; C# Windows credential, tray, power and CLI APIs are not portable implementations.

| Port | Where it stopped | Next step per its own plan |
|---|---|---|
| Rust (`rust_port`, last commit 2026-10-23) | M0 incomplete: P1 verified; core-only P2 blocked (exports mismatch on a nested HTTP exception; deadline-contract correction unbuilt); GPUI production gate and macOS 12 runtime blocked; M1–M9 not started. See `plans/README.md` in the worktree. | Restore launch disk reserve, build and verify the deadline amendment, compare two new exports, finish P2 regression, then request P3. |
| Swift (`swift_port`, last commit 2026-10-19) | Implementation paused after a manual preview; all 778 production-native rows and 27 correction scenarios open; native GUI startup and offline-research fixes authored, unverified. See `plans/STATUS.md` in the worktree. | Verify the AppKit entry and recorder fixes, rerun the full native smoke. |
