[← Documentation index](./README.md)

# Remaining work

The single list of everything still open in the Trading Hub project: the canonical C# app (`memoshi`), its validation, release, upstream maintenance and the Rust/Swift ports. Verified results live in the [validation dashboard](./TRANSLATION_STATUS.md); checks that need accounts, networks or hardware are detailed in the [external acceptance checklist](./external-acceptance.md). This page says what is left, why, and what would close it.

**Snapshot (2026-12-18):** `memoshi` is at `f69324c` (PRs #18–#29, merged 2026-11-19; each PR passed macOS, Windows x64 and Windows ARM64, and the final tree `a395d10` is identical to the green PR #27 run). The installed Mac app is `f69324c`, rebuilt and installed on 2026-12-10. The [review of #18–#29](./TRANSLATION_STATUS.md#review-of-prs-1829--2026-12-18) found two order-path defects, fixed on `fix/review-close-ahead-and-amend-bound`. Upstream (`ralphtradesz/trading-hub`) has **0 pending commits** since the reviewed `1d5a774` (checked 2026-12-18). Both ports are 335 commits behind `memoshi` and paused.

Priorities: **P0** blocks safe use of the current code, **P1** should come next, **P2** is improvement or deferred work.

## 1. Decisions needed from the owner

| # | Decision | Context | Options |
|---|---|---|---|
| D1 | Trading date of evening sessions | Since `3bbedbb` a session starting at or after 12:00 (CME Sunday 18:00) belongs to the next trading date. Strategies that filter by weekday see Monday instead of Sunday; daily-loss-limit days are unchanged. | **Decided 2026-11-19: keep.** Already documented in [Strategies](./estrategias.md) and pinned by `SessionTradingDateTests`. |
| D2 | Explicit strategy reprice of a triggered stop | A strategy's own reprice could cancel a triggered stop's executing MARKET child and send a replacement. | **Decided 2026-11-19: refuse every amendment of an executing child.** Merged in #19. |
| D3 | Binance Reverse confirmation | Reverse is refused when Binance's position `updateTime` is older than the earlier orders' last update, even by 1 ms. | **Decided 2026-11-19: keep strict.** |
| D4 | Tradovate unreported amendment | An entry amendment of an order the venue never reports held the account's send turn until it was cancelled. | **Decided 2026-11-19: 30 s bound.** Merged in #19; the 2026-12-18 review fixed the bound to count only time the order went unreported. |
| D5 | Bybit saves on Windows | During a persistent sharing conflict each save, including the one before a reduce-only order, waits up to about 1 s. | **Decided 2026-11-19: keep.** |
| D6 | Lab runner P&L freshness | Open P&L-only runner saves are written at most once a minute, so the headless lab's estimate can be a minute old. | **Decided 2026-11-19: keep.** |
| D10 | KVS forming-bar semantics | A forming bar starts each live update fresh: a value the update does not assign is `na`, matching a full recalculation (Pine `var`-style carry-over is not implemented). | **Decided 2026-11-19: keep** (a carry-over keyword is a separate language-design item). |
| D11 | Install procedure | The 2026-12-10 install of `f69324c` replaced the app without the byte-verified rollback copy earlier installs took. The installer does not write to user data, and none was reported lost. | Decide whether every install keeps the backup step (the earlier convention) or only order-path releases do. |
| D12 | Upstream feature requests | Upstream issue #2 asks for Rithmic R\|Trader Pro plugin mode, Bookmap-style heatmap and trade bubbles, full MBO, and historical L2/MBO replay and backtesting. Upstream issue #3 is a data vendor (AssetFeed) offering a social-mentions indicator. | Out of current scope unless you select them. MBO and historical depth would need a provider that serves them (Rithmic MBO, Databento MBO). |

## 2. Ship the current work (P0)

1. Merge `fix/review-close-ahead-and-amend-bound` once all three platforms are green on one tree:
   - Rithmic refused an entry on **another contract** when a close went ahead of it.
   - The Tradovate amendment bound counted the wait for an earlier reply, so it could refuse at once.
2. Install the merged build after a fully quit app and a byte-verified backup.
3. **Disk:** this Mac had **2.7–9 GB free** (99–100% full) on 2026-12-18. A full local suite has already hit `ENOSPC` once. Free space before long local runs, recording or installs, and keep evidence and `TMPDIR` on the external volume.
4. Watch the first real sessions for the behaviour that touches saved data:
   - Hourly candle caches written by older builds are refetched, so expect some extra downloads.
   - A cache refresh now keeps bars the provider no longer serves.
   - Hyperliquid months before its 5,000-candle window are not fetched unless already cached.
   - Chart alerts are parked instead of deleted on symbol switches.
5. Compare CPU and memory with the previous build (P1). The app showed about one busy core (UI thread) and a stable ~7 GB working set with a live footprint chart on 757,020 bars. There is no baseline yet.

## 3. C# app: engineering follow-ups

### Order path and durability
| P | Item |
|---|---|
| P2 | Simulated/replay accounts and the live strategy runner still write durable state on the UI thread (~70–90 ms per order); moving it off needs a strategy-execution redesign (deliberate earlier decision). |
| P2 | `Partial_native_close…` flake: proven durable-write latency under an fsync storm; only a longer fixture bound would cure it (needs approval). |
| P2 | Two order-path fixes have Tradovate-only tests; Binance shares the code (parity tests are defensive). |
| P2 | `FakeRithmicServer` reports positions for `ESZ6` only, so cross-contract Rithmic cases need a hand-published position. Per-contract positions would let more admission and close cases be tested. |

### Data and feeds
| P | Item |
|---|---|
| P1 | IB now requests 60-minute bars (`1 hour`); verify pacing and session-aligned hours against a real TWS/Gateway session. |
| P2 | Only Hyperliquid implements `IKlineWindow` (#25). Other venues whose candle history is a sliding window could opt in so their early months aren't cached as empty. |
| P2 | Legacy caches holding only sparse finer bars cannot be told apart from real hourly bars (rare; refetch on demand). |
| P2 | A cache refresh drops all retained bars if one overlaps a fresh bar (a venue that re-anchored its candles). This is a documented shortcut in `KlineHistory`; resolve conflicts per bar if venues re-anchor often. |

### Charts, alerts and UI
| P | Item |
|---|---|
| P2 | A bar close that lands in the same UI tick as a history rebuild is not checked by alerts. |
| P2 | Parked alerts are not updated when an indicator is removed while the chart shows another instrument. |
| P2 | Parked/unreadable-drawings status messages can be overwritten by the "ready" message when history finishes loading. |
| P2 | Workspace save cache keeps the full text of every saved drawings file for the session (bounded; a hash would do). |

### Studies
| P | Item |
|---|---|
| P2 | Each closed-bar library study keeps its own copy of the candle history (SS-12). |
| P2 | Remaining helper duplication needs shared helpers in `StudyMath` (SS-13). |
| P2 | `FlowByExchange`'s 24-hour ranking still loops its window each frame (memory is bounded). |
| P2 | "Line break continue/reverse" semantics in the sweep studies depend on the original author's intent; confirm before changing. |

### KVS scripting
| P | Item |
|---|---|
| P2 | The Windows directory watcher added for edited copies has not run on Windows hands-on. |
| P2 | One-line `if/else` (#28) handles bodies without nested braces only; nested bodies still need the multi-line form. |

### Localization tooling
| P | Item |
|---|---|
| P2 | Wire URLs and JSON templates are carried as identity "translations" in `overrides.json`; teach the extractor to skip URL/JSON-shaped literals and drop those entries. |

## 4. Tests, CI and tooling

| P | Item |
|---|---|
| P1 | macOS hosted runners are often unavailable: on 2026-11-19 the macOS job of 3 of the last 4 `memoshi` push runs was cancelled before any step ran. Consider a self-hosted Apple Silicon runner or a scheduled re-run policy. |
| P1 | Flakes to watch. Fixed test-only: `FeedReviewDerivativesTests` cleanup on Windows (retries), `ExecutionIntegrityTests.SuccessorCannotResetFlatHistory…` (waits for the receipt acknowledgement), `LangTests.Restart_replacement_waits_for_predecessor_exit…` (60 s waits). Still open: `LocalApiSettingsTests.A_port_change_restarts_on_the_new_port_and_the_old_port_refuses` (failed once under full-suite load, passes alone); the Windows `vstest` testhost-connect timeout (once, x64); `BybitExecutionFactsTests.Ordinary_opposite_orders_cannot_become_opening_exposure_after_permission_is_revoked_during_metadata(Limit)` (failed once under load, 5 of 5 alone, not investigated). |
| P1 | The macOS safety-scene Tradovate fixture failure now prints diagnostics and the contract-lookup retry is fixed; confirm it stays green. |
| P2 | Liquidation-stream tests poll a condition with a 10 s deadline because `DerivativesData` exposes no event to await. |
| P2 | The Bybit keep-alive ping fix (#29) has no test: the ping fires every 20 s on a live socket. |

## 5. External acceptance (needs accounts, network, hardware or presence)

Details and procedures: [External acceptance checklist](./external-acceptance.md). None of these is needed to use the app in simulation; each closes a gap the dashboard lists as unverified.

| Area | Checks |
|---|---|
| Broker demo/testnet | Binance USDⓈ-M demo ([plan](./binance-demo-session.md)), including dragging a partly filled website order; Bybit demo/testnet; Tradovate demo with opt-in exchange-side OCO ([checklist](./native-protection-demo-checklist.md)) and the unreported-amendment bound; Rithmic/AMP paper, including the close-ahead refusal on one contract and the unaffected other contract; IB market data. |
| Accounts and sign-ins | Real Claude Code and Codex requests; TradingView research sign-in; Longbridge OAuth; webhook and Telegram alerts; options-data and ETF-flow connections with your keys. |
| Network | Deribit and Polymarket from an unrestricted network; a real Hyperliquid candle request beyond its 5,000-candle window. |
| Hardware and presence | Sleep/lid/wake while connected; sustained load and heat; physical power loss; a real Intel Mac; hands-on Windows 10/11 (installer, Credential Manager, tray, DPI, brokerage, the rename retry and IPv6 port probe). |
| Packaged app lifecycle | Native tray hide/reopen and automatic language restart on a freshly packaged build (isolated runs disable the tray by design); position-bearing Quit on the installed build. |
| Extensions | Any additional third-party strategy or indicator needs its own selected source/version and isolated replay. |
| Translations | Native-speaker review of the machine-translated Spanish and Simplified Chinese text (10,608 entries each), especially the 63 texts added by #22 and later additions. |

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
| Upstream issues | #2 (feature request) and #3 (vendor indicator offer) are open on the original repository; see D12. |
| Fork survey | Last full survey 2026-11-15 (53 forks; only KVP had new work, adopted through `97a8521`). It is overdue; repeat it. byfor11's Intel packaging idea was adopted. |

## 8. Rust and Swift ports (paused; resume only on explicit instruction)

Both worktrees are untouched by C# work, 335 commits behind `memoshi`, and contain their own agents' uncommitted changes (Rust 51 status entries including untracked M0 characterization work, Swift 8). Each must deliberately adopt an exact reviewed `memoshi` SHA before continuing; C# Windows credential, tray, power and CLI APIs are not portable implementations.

| Port | Where it stopped | Next step per its own plan |
|---|---|---|
| Rust (`rust_port`, last commit 2026-10-23) | M0 incomplete: P1 verified; core-only P2 blocked (exports mismatch on a nested HTTP exception; deadline-contract correction unbuilt); GPUI production gate and macOS 12 runtime blocked; M1–M9 not started. See `plans/README.md` in the worktree. | Restore launch disk reserve, build and verify the deadline amendment, compare two new exports, finish P2 regression, then request P3. |
| Swift (`swift_port`, last commit 2026-10-19) | Implementation paused after a manual preview; all 778 production-native rows and 27 correction scenarios open; native GUI startup and offline-research fixes authored, unverified. See `plans/STATUS.md` in the worktree. | Verify the AppKit entry and recorder fixes, rerun the full native smoke. |
