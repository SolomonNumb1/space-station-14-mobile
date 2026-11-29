# Tested Servers & Compatibility

Status overview of Space Station 14 servers tested on Android.

> [!NOTE]
> Most entries below come from an automated hub sweep run on **November 27, 2026** on an Android emulator (`4 GB` RAM, guest/unauthenticated mode) **before** the November 29 fixes for `SerializationManager` deadlocks (`43/66` engines) and `HubClient` networking. Servers that timed out at `EngineLoaded` on November 27 should be re-tested on `v1.4.0+`.

## Manual Verification (`v1.4.0`, Nov 29, 2026)

| Server | Engine | Stage Reached | Notes |
| --- | --- | --- | --- |
| Goob Sigma (`ss14s://sigma.goobstation.com`) | `293.0.0` | Live round (`MobObserver`) | Authenticated login, lobby, joined active station (`NTTG Box Station EV-675`) |
| Wizard's Den Lizard (`ss14s://lizard.spacestation14.com`) | `297.0.0` | Connected (auth gate) | Bundled engine, UDP handshake completed |
| Offline Sandbox | `297.0.0` | Live sandbox | Built-in offline launch |

The `android-engines` release provides **66 pre-built engines** matching **91 of 92** reachable servers from the top 100 hub list at release time (`[EN][MRP] Harmony` on `283.1.3` had no matching branch build).

## Automated Hub Sweep Summary (Nov 27, 2026)

| Result | Count | Meaning |
| --- | ---: | --- |
| `PASS` | 38 | Engine and content downloaded; client connected to the server |
| `SERVER_GATE` | 21 | Engine and content loaded and handshake succeeded; server denied guest/unwhitelisted connection or returned a server-side error |
| `TIMEOUT` | 17 | Exceeded test timeout (`6` at `EngineLoaded`, `5` at `Connected`, `6` at `LauncherStarted`) |
| `FAIL_DOWNLOAD` | 6 | Content download failed (`HttpRequestException: Connection failure` in `AczClient`) |
| `FAIL_OOM` | 1 | Process killed by `lowmemorykiller` on `4 GB` emulator |
| `OFFLINE` | 4 | Server did not respond to `/info` |
| **Total** | **87** | |

## Connected Servers (`PASS` — 38)

| Server | Engine | Address | Sweep Time |
| --- | --- | --- | ---: |
| [EN][MRP] Rouny's Marine Corps Alamo [US East] | `264.0.14-fix-physics` | `ss14://104.243.34.95:1212` | 590.4s |
| 📚 Space Stories - Marine Corps Core 🌍 [TTS] | `264.0.2-fix-physics` | `ss14s://spacestories.club/core` | 953.0s |
| 👽 МЁРТВЫЙ КОСМОС 🚀 Титан [TTS] \| ОБНОВЛЕНИЕ | `295.0.2` | `ss14s://f2.deadspace14.net` | 486.0s |
| [MRP] 💜❤️ LUST STATION: СПЕКТРУМ 🔥[18+][ОБНОВЛЕНИЕ] | `289.0.3` | `ss14s://server.ss14.org/spectral/` | 288.8s |
| [EN] Wizard's Den Lizard [NA West] | `297.0.0` | `ss14s://lizard.spacestation14.com` | 226.3s |
| 🐟 РЫБЬЯ СТАНЦИЯ: ПЕРСЕЙ\|ПОМОЩЬ НОВИЧКАМ | `289.0.3` | `ss14s://server.ss14.org/perseus/` | 321.8s |
| [RU] [MRP] 🌌DeepLagoon Station 🌠[18+] | `292.0.2` | `ss14://deep-lagoon-ss14.ru:1212` | 268.7s |
| Goob Sigma ᴇᴜ-ᴡ !!!!!Voice Chat!!!!! \| We appreciate you, even if you need a break. | `293.0.0` | `ss14s://sigma.goobstation.com` | 326.0s |
| [EN][MRP] Misfits: Nuclear Wasteland 2296 | `295.0.1` | `ss14://play.misfitsystems.net` | 517.9s |
| [RU] 🦅 Imperial Space \| Созвездие Кассиопея \| Добавили TTS | `277.2.0` | `ss14://cassiopeia.imperialconnect.space:1213/` | 465.5s |
| [EN][MRP] Frontier \| Hypatia [US 1] | `267.3.0` | `ss14://hypatia.frontierstation14.com:1212` | 343.9s |
| [EN][MRP] 𓆟 \| Carpmosia | `290.0.4` | `ss14://play.carp.gg:28968` | 201.6s |
| [EN] TraumaStation [Blood Cult Update] | `297.0.0` | `ss14s://server.traumastation.com` | 382.4s |
| [EN] Wizard's Den Leviathan [NA East] | `294.0.3` | `ss14s://leviathan.spacestation14.com` | 226.7s |
| [EN][MRP+] Byrd Station \| IPCs are valid too! | `267.4.9` | `ss14s://byrdstation.space` | 793.6s |
| [EN][MRP] Monolith \| Babel [EU West] | `295.0.3` | `ss14://ceres.atmosia.org` | 391.2s |
| 🔥 Lost Paradise - Main ❤️ [18+][RU] | `295.0.3` | `ss14s://lost-paradise.space/` | 349.6s |
| 👽 МЁРТВЫЙ КОСМОС 💖 Эрида [TTS][18+] | `293.0.0` | `ss14s://erida.deadspace14.net` | 476.9s |
| 👽 МЁРТВЫЙ КОСМОС 🚩 Союз-1 [TTS] \| ОБНОВЛЕНИЕ: МАГАЗИН СОВЕТСКИХ КРЕДИТОВ | `276.0.0` | `ss14s://s1.deadspace14.net` | 689.8s |
| 💙 Senrai Station \| ОБНОВЛЕНИЕ \| ДРАКОН \| TTS \| | `291.0.0` | `ss14://senrai.cyou:1212` | 600.2s |
| ☢️ Corvax — FALLOUT ☢️[TTS] | `275.1.0` | `ss14s://corvaxforge.ru/server/fallout/` | 597.5s |
| 👽 МЁРТВЫЙ КОСМОС 🚀 Деймос [TTS] \| ОБНОВЛЕНИЕ | `295.0.2` | `ss14s://f3.deadspace14.net` | 549.9s |
| 🪐Radiant sector — Frontier [18+][TTS]🪐 | `283.1.5` | `ss14://frontier.radiant-sector.ru` | 306.8s |
| 📚 Space Stories - Marine Corps Flux 🌑 [TTS] | `264.0.2-fix-physics` | `ss14s://spacestories.club/flux` | 837.4s |
| [ES] Estacion Capibara 14 V2 [Español] [Traducido] | `293.0.0` | `ss14s://server.estacioncapibara.com` | 426.5s |
| [18+] 🛡️ Space Front / Erp Marine ❤️ [TTS] | `264.0.16` | `ss14://185.97.255.21:1212/` | 1046.0s |
| [EN][MRP+] STALKER 14: New World | `268.0.0` | `ss14://67.177.45.201:1212` | 668.5s |
| [NEW] [RU] ⚔️ DREAM PVP \| ОБТ | `295.0.3` | `ss14://91.214.70.13:27021/` | 238.1s |
| [EN] Monkestation: 14 times the lag! | `293.0.0` | `ss14://ss14.monkestation.com` | 773.8s |
| [BR][MRP] Moonlight Station | `295.0.1` | `ss14://198.22.204.17:57957` | 745.7s |
| 🔥 SCP: Project Fire ► HOLY-█████ [БЕТА] [TTS] | `289.0.3` | `ss14s://server.ss14.org/fire/` | 381.2s |
| Goob Alpha ᴇᴜ-ᴡ \| God left this place a long time ago. | `293.0.0` | `ss14s://alpha.goobstation.com` | 336.4s |
| [EN][MRP] Frontier \| Maunder [EU 1] | `267.3.0` | `ss14://maunder.frontierstation14.com:1212` | 292.2s |
| 🐉 Мини-Станция \| Войс-чат \| TTS | `295.0.2` | `ss14s://ss14.ministation.ru` | 382.2s |
| [EN] Wizard's Den Raptor [NA East] | `294.0.3` | `ss14s://raptor.spacestation14.com` | 188.5s |
| Маппинг сервер | `275.1.0` | `ss14://93.88.206.158:24449/` | 380.0s |
| 🌌[RU][NoSS14] 3d think 🧦🧦 | `292.0.0` | `ss14s://cinka.ru/meow/3d` | 41.8s |
| [RU][Sandbox]SMoke of Anarchy[TTS][NRP] | `296.0.0` | `ss14s://sandbox.ss14.smokeofanarchy.ru/` | 184.1s |

## Reached Server Gate (`SERVER_GATE` — 21)

Client downloaded the engine/assets and completed the network handshake, but the server rejected the unauthenticated/unwhitelisted test account or returned a server error.

| Server | Engine | Address | Gate / Response |
| --- | --- | --- | --- |
| 💙 ARCANE - Станция Нирвана 🌀 [18+][MRP] | `293.0.0` | `ss14://nirvana.arcane-station.ru` | Discord account link required |
| [EN][MRP][18+][PvPvE] Wolfgate | `291.0.4` | `ss14://wolfgate.a13.info:1212` | Whitelist required |
| 🌌[RU][MRP][TTS] Время Приключений | `294.0.3` | `ss14://193.164.18.155:1212` | Discord account link required |
| [EN][MRP][18+] Hardlight Sector [Hybrid station gameplay][Shipsaving] | `275.2.7` | `ss14://game.hardlight.space` | Whitelist required |
| [EN] Funky Station - Cirno | `268.0.8` | `ss14://play.funkystation.org` | Whitelist required |
| [EN][MRP] Delta-V (Ψ) \| Apoapsis [NA East 1] | `275.2.7` | `ss14s://apoapsis.deltav.gay` | Server user data load failed (`Disconnected`) |
| [EN][MRP][18+] Euphoria Station | `275.2.7` | `ss14://euphoria.game-server.cc` | Whitelist required |
| [RU][TTS] SS220 Perseus ✅ | `277.2.5` | `ss14://ss14.ss220.club:80/perseus` | Server access restricted (whitelist/verification gate) |
| [EN][MRP][18+] Triad Sector [Shipsaving] | `289.0.7` | `ss14://167.114.208.59:1212` | Whitelist required |
| [EN][RP][18+] Afterlight [US East] | `290.0.0` | `ss14://158.69.54.224:1212/` | Discord account link required |
| [FRP] 💜❤️ LUST STATION: ВЕНЕРА 🔥[18+][ОБНОВЛЕНИЕ] | `289.0.3` | `ss14s://server.ss14.org/venus/` | Server access restricted (whitelist/verification gate) |
| [EN][MRP] Wizard's Den Salamander [NA West] | `294.0.3` | `ss14s://salamander.spacestation14.com` | Whitelist required |
| [EN][MRP][18+] Wayfarer [US Central] | `267.3.10` | `ss14://46.110.37.83:1212/` | Whitelist required |
| [UA][MRP]💙💛 Пірати з Троєщини 💙💛 | `293.0.0` | `ss14://troyeschina.space:1212/` | No response from remote host during handshake |
| 🛰️ CorvaxGoob — 🌕 Люмен 🪐 [MRP+] [TTS] | `293.0.3` | `ss14s://game1.station14.ru/lumen/server` | Server access restricted (whitelist/verification gate) |
| 🪱 [RU] Wormix Station [HRP] [18+] | `270.1.5` | `ss14://wormix14.site` | Server access restricted (whitelist/verification gate) |
| 💙 ARCANE - Станция Атараксия ✨ [18+][MRP] | `293.0.0` | `ss14://ataraxia.arcane-station.ru` | Discord account link required |
| 🌟 Corvax — Вега 🌟[TTS][18+] | `295.0.2` | `ss14s://game1.station14.ru/wega-main/server` | Server access restricted (whitelist/verification gate) |
| [EN][MRP][18+] Lone Star - Coyote | `267.3.0` | `ss14://65.109.19.57:1212/` | Whitelist required |
| 🛰️ Corvax — Вайтлист ☕[TTS] | `293.0.1` | `ss14s://game1.station14.ru/wl/server` | Whitelist required |
| Blimpuf Station | `283.1.7` | `ss14://blimpuf.space/` | Whitelist required |

## Timed Out in Pre-Fix Sweep (`TIMEOUT` — 17)

Run before the November 29 `SerializationManager` Android deadlock fix; `EngineLoaded` hangs were the primary symptom of that bug.

| Server | Engine | Address | Last Stage |
| --- | --- | --- | --- |
| [MRP] Omu Pelican ᴺᴬ⁻ᴱ \| Chicken or the egg? | `270.1.8` | `ss14s://pelican.projectomu.org` | `Connected` |
| 👽 МЁРТВЫЙ КОСМОС 🌠 Cектор Колосс [Frontier] | `291.0.4` | `ss14s://sf.deadspace14.net` | `LauncherStarted` |
| 💥 Russian Marine Corps [LARP] [TTS] // Ньюмед, Техника, Новые режимы | `295.0.2` | `ss14://91.214.70.21:1212/` | `EngineLoaded` |
| [EN] [LRP AND MRP] RatBite Station -  \| Powergamer? I don't even know her! | `270.1.0` | `ss14://136.243.32.120:25507` | `Connected` |
| 🌀 Corvax — Frontier 🌀[TTS] | `291.0.2` | `ss14s://corvaxforge.ru/server/frontier` | `EngineLoaded` |
| StarHorizon - Frontier [💫] [18+] | `268.1.0` | `ss14://ss14.starhorizon.ru:1212` | `EngineLoaded` |
| [RU][TTS] SS220 Orion ✅ | `277.2.5` | `ss14://ss14.ss220.club:80/orion` | `EngineLoaded` |
| [EN] [NEW] S.T.A.L.K.E.R. - ☢️Zona 14☢️ Stalker Roleplay | `288.1.4` | `ss14s://zona14.t33.cz/` | `Connected` |
| [RU][SS220] ✨ Exodus: Draco [Frontier] | `277.2.5` | `ss14://ss14.ss220.club:80/exodus-draco` | `Connected` |
| 👽 МЁРТВЫЙ КОСМОС 🌌 Луна - Frontier [TTS][18+] | `293.0.1` | `ss14s://main.luaworld.ru` | `LauncherStarted` |
| ❄️[RU][MRP]Siberia Server ❄️ | `266.0.0` | `ss14://92.124.149.101:1216/` | `EngineLoaded` |
| 🛰️ CorvaxGoob — 🌌 Войд ☄️ [MRP] [TTS] | `293.0.3` | `ss14s://game1.station14.ru/void/server` | `Connected` |
| [EN][MRP][18+] Claw Command Station [offline = search browser] | `294.0.3` | `ss14://102.129.155.155:37870/` | `LauncherStarted` |
| [BR][MRP] Dumont Station | `293.0.1` | `ss14s://jogar.dumontstation.online` | `LauncherStarted` |
| [EN][HRP] Persistence Mapping | `295.0.1` | `ss14://148.113.213.150:1215/` | `LauncherStarted` |
| [EN] Funky Station - Marisa (FORKY PLAYTEST) | `289.0.5` | `ss14://play.funkystation.org:1214` | `EngineLoaded` |
| 🛰️ CorvaxGoob — Мейн 🚀 [MRP] [TTS] | `293.0.3` | `ss14s://game1.station14.ru/main/server` | `LauncherStarted` |

## Download Failures (`FAIL_DOWNLOAD` — 6)

Failed during `AczClient.DownloadManifestBuildAsync` with `HttpRequestException: Connection failure`.

| Server | Engine | Address |
| --- | --- | --- |
| [EN][MRP]🌟Starlight🌟 {α} Alpha | `295.0.3` | `ss14://starlight.network:31201` |
| [EN][MRP+]🌟Starlight🌟 {β} Beta | `295.0.3` | `ss14://starlight.network:31202` |
| [EN][HRP]🌟Starlight🌟 {ϵ} Epsilon | `295.0.3` | `ss14://starlight.network:31203` |
| [UA]🟦🟦🟨🟨 Колоніальні морпіхи УКРАЇНСЬКОЮ | `264.0.2-fix-physics` | `ss14://178.63.41.122:1414/` |
| MRIYA MAPPING | `294.0.2` | `ss14://178.63.41.122:1313/` |
| [EN][MRP]🌟Starlight🌟 {γ} Gamma | `295.0.3` | `ss14://starlight.network:31206` |

## Memory Limit on 4 GB Emulator (`FAIL_OOM` — 1)

| Server | Engine | Address | Notes |
| --- | --- | --- | --- |
| [EN][MRP+] Colonial Marines Universe \| Playtest | `295.0.2` | `ss14s://cmu.cm-ss13.com` | Killed by `lowmemorykiller` at `EngineLoaded` (`885.9 MB` cache on 4 GB RAM emulator) |

## Unreachable at Test Time (`OFFLINE` — 4)

| Server | Engine | Address |
| --- | --- | --- |
| [WL] Акила Стейшен \| Ивенты От Игроков | `293.0.3` | `ss14://87.228.106.124:1212` |
| [EN][HRP][18+] T.E. Sector | `274.0.0` | `ss14://169.0.198.75:1213/` |
| Z's Plane of Oblivion | `294.0.3` | `ss14://zpo.ddns.net` |
| Rocket 69. A Fallout roleplay game. [18+][MRP][RUS]. | `286.0.3` | `ss14s://dark-haven.xyz/EchoFallout` |
