EQDM - EVERQUEST LEGENDS DAMAGE METER

EQDM is a lightweight, real-time combat log parser and damage meter for EverQuest Legends. It watches the active character log, identifies combat events, and presents damage, healing, mitigation, pet ownership, and ability details in a Windows desktop interface.


PROJECT STATUS

EQDM is under active development. Important results should be compared with the original game log. Please report any log format the parser does not yet recognize.


FEATURES

LIVE ENCOUNTER TRACKING

- Monitors the newest eqlog_*.txt character log in real time.
- Identifies the character and server from the log filename.
- Ends an encounter five seconds after the last active enemy is cleared, or after 60 seconds of combat inactivity. A mesmerized enemy can keep the pull open longer.
- Displays encounter duration, total character damage, encounter DPS, and rolling current DPS.
- Uses a 10-second rolling window for Current DPS.
- Keeps the 100 most recent completed encounters in Encounter History, with an average of the last ten.
- Graphs whole-pull damage per second, and can split one pull's ranking by enemy.
- Shows recast bars from "You begin casting" using the recast column in spells_us.txt.
- Raid Tracker groups Classic and Kunark bosses, records D0–D4 clears from the character log, and shows the weekly bonus-loot reset separately from estimated boss loot replay windows.
- Enable Mote/Fragment Tracking under Settings → Alerts & Voice to announce matching live loot lines with a voice of your choice.
- Session Details counts Motes and Fragments separately, including stacked pickups from reward chests. Use **Populate session from last 3h of log** to recalculate recent loot from the log.
- Items searches the live EQ Legends Wiki. Quest Tracker uses a cached quest-title list for suggestions, refreshes it when stale at startup or through **Refresh list**, and opens full quest titles live even before they appear in the cache. Both tabs only show details the wiki provides.
- Item and spell previews go to +11. Rank XI spells keep rank X mana/endurance costs. Gear uses the wiki's +11 stat page if available; otherwise regular stats are estimated, and you can enter exact Amplification heroic bonuses from the in-game tooltip for the current session.
- Loot rows name Plane of Sky quests and opened quest pages that use the item.
- Returns from a selected historical encounter to the live display when a new fight begins.
- Supports manual encounter reset.


DAMAGE AND OFFENSE

EQDM tracks supported combat log lines for:

- Melee attacks and combat abilities.
- Direct spell damage.
- Damage-over-time ticks.
- Reactive and damage-shield damage.
- Physical critical hits and spell critical hits.
- Misses, spell resists, and fizzles.
- Damage and DPS by combatant and ability.
- Percentage contribution to total encounter damage.

The Offense view includes hits, misses, critical-hit percentage, spell-critical percentage, resisted spells, fizzles, average/low/high melee hit, an ability chart, and an ability-by-ability damage table. EQDM does not estimate double, triple, or quad attacks.


HEALING

- Tracks actual and potential healing when both values are available in the log.
- Separates direct heals from heal-over-time ticks.
- Calculates total healing and HPS.
- Tracks healing criticals and healing-critical percentage.
- Provides healing totals by ability.

Healing is associated with an active combat encounter. Out-of-combat healing does not create a damage encounter by itself.


DEFENSE AND MITIGATION

- Tracks incoming damage by source and ability.
- Tracks dodge, parry, block, and riposte outcomes.
- Tracks supported melee and spell absorption outcomes.
- Melee includes gore, slam, rend, gnaw, lash, and flurry.
- Damage shields of any skill name are counted, including thorns, flames, and frost.
- Tracks incoming spell resists.
- Shows mitigation as a percent of incoming hits that were dodge, parry, block, riposte, absorb, or resist, plus counts for each outcome.

EQDM reports the results written to the log. It does not estimate unlogged armor values, resistance rolls, or hidden server-side mitigation.


GROUPS, PETS, AND CHARM

- Detects solo and group state from group-related log messages.
- Tracks known group members and their combat contributions.
- Recognizes conventionally named owned pets and maps their damage to their owner.
- Correlates charm casts with successful "has been charmed" messages.
- Handles failed or resisted charm attempts without assigning ownership.
- Removes or replaces controlled-pet ownership when charm wears off, the owner leaves, or another charm succeeds.
- Preserves valid local charm state across solo and group transitions.
- Keeps damage dealt during a valid charm period attributed to the controlling player after charm breaks.
- Shows pets as separate ranked combatants or combines pet damage into the owner's DPS row.
- Provides an expandable PET DMG ability group so individual pet attacks remain visible.

Charm attribution depends on the order and visibility of the corresponding cast, success, and wear-off messages in the local log. If the game client does not write one of these events, EQDM cannot reconstruct information that was never logged.


PLANE OF SKY

- Tracks class quests, required parts, and loot from the character log.
- After `/out inventory` in game, Scan dump syncs bags, bank, and Hoard from `Character_server-Inventory.txt` next to the Logs folder.
- Dragon's Hoard is included only when that window is open at a banker. Scan dump warns if the Hoard section is missing and does not zero Hoard counts.
- A class card turns gold with an unlocked label when every Sky quest for that class is completed.
- List all needed items shows remaining Sky quest parts grouped by island and boss. Click the button again after looting or completing a quest to refresh.
- Loot rows name the Plane of Sky quest that uses a drop. The mob loot table also lists other quests and recipes from the wiki.
- Currency-tab Wind Runes still follow the log, because that tab is not in the inventory dump.


REINCARNATION

- The Reincarnation tab shows the recorded AA rank and the total passive benefit at ranks I, II, and III for each of the 16 classes and 16 playable races. Progress is saved by character and server in `reincarnation.json` beside the executable.
- EQDM scans the selected log's history and watches for local AA gain or upgrade messages naming a reincarnation AA. It does not infer a reincarnation from chat, a token drop, or a level change. If a rank was never logged, use the in-game Alternate Advancement window and select the displayed rank on the matching row. **Auto** clears the manual entry; it does not erase log evidence.
- With Kunark, reincarnation requires a level-55 loadout with three classes, its race at the cap, and a token. The Loadout window resets all four to level 1; other loadouts that share those classes or race can also drop in level.
- Each class or race gets stronger passive bonuses through AA rank III. Classes also unlock a shared-cooldown activated ability at III. Completionist rewards exist for class and race progress. Reincarnating past III can still raise the seven primary attribute soft caps but does not award rank IV; EQDM does not use AA rank to calculate lifetime reincarnations, stat caps, or the releveling XP penalty.
- The [November 10 notes](https://www.everquestlegends.com/patch-notes/eql-update-notes-11-10-2026) describe the reset and AA rules. The [November 17 notes](https://www.everquestlegends.com/patch-notes/eql-update-notes-11-17-2026) cover the Void-Touched token (third eligible weekly task, then speak to a Voidling) and the Dungeon Crawler token (five eligible crawls; moved to Kunark at launch). The [wiki AA reference](https://eqlwiki.com/Alternate_Advancement#Special_AAs) lists the bonuses. The [community mechanics guide](https://siorthoir.com/knowledge/mechanics/reincarnation.md) documents token routes, stat-cap growth, and XP testing; its estimates are not treated as tracker inputs.


GETTING STARTED

PORTABLE RELEASE

The intended distribution format is a self-contained Windows portable ZIP.

1. Download the EQDM ZIP for your Windows architecture.
2. Extract the entire ZIP to a normal writable folder.
3. Run EQLDamageMeter.exe from the extracted folder.
4. If Windows SmartScreen appears for an unsigned development build, review the publisher and file source before deciding whether to run it.

Do not run EQDM directly from inside the ZIP. The application stores settings.json beside the executable, so the extracted folder must be writable if you want the selected log location to be remembered.

A self-contained portable release includes the required .NET runtime. It does not require an installer, registry entries, a Windows service, or a separate .NET installation.


ENABLE EVERQUEST LOGGING

EQDM requires the game client to write combat messages to a character log. In EverQuest Legends, enable logging with this in-game command:

    /log on

The default log folder is:

    C:\Users\Public\Daybreak Game Company\Installed Games\EverQuest Legends\Logs

EQDM selects the most recently updated eqlog_*.txt file in that folder. Use the Logs button if your game is installed elsewhere or you want to monitor another Logs folder.


USING THE APPLICATION

1. Start EverQuest Legends and enable logging.
2. Start EQDM and confirm that the header shows LIVE - Monitoring log.
3. Enter combat. The display begins calculating after the first qualifying combat events.
4. Select a player or pet in the ranking to inspect Offense, Defense, and Healing details.
5. Enable Combine pet DPS with owner to roll normal and charmed pet damage into the owner's ranking.
6. Open the DPS overlay for a compact fight ranking. Click a combatant to expand or collapse their spell and skill damage in place. With **Combine Pet Damage** enabled, the owner's total includes each pet and the expanded breakdown shows each pet's DPS by name. Unlock the overlay to click its rows.
7. Select a completed fight in Encounter History to review it. A new fight automatically returns the display to live data.
8. Use Reset when you want to discard the current encounter manually.


ACCURACY AND LOG LIMITATIONS

EQDM is a log parser, so its results are only as complete as the messages visible to and recorded by the local game client. Results can be affected by:

- Logging being disabled or interrupted.
- Starting EQDM partway through a fight.
- Combat messages outside the client's logging or visibility range.
- New or changed EverQuest Legends message formats.
- Ambiguous NPC names or multiple entities with identical names.
- Missing charm cast, success, resist, failure, or wear-off messages.
- Operating-system or game-client interruptions while the log is being written.




PRIVACY

EQDM reads EverQuest Legends text logs from the local computer and calculates statistics locally. The current application does not require an account or upload combat logs to a remote service.



DISCLAIMER

EQDM is an unofficial, fan-made utility. It is not affiliated with, endorsed by, or sponsored by Daybreak Game Company LLC. EverQuest and related names and marks are the property of their respective owners.
