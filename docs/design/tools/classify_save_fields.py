#!/usr/bin/env python3
"""Generates docs/design/save-field-classes.json (+ save-item-classes.csv) for the own-saves/world-sync design.

Inputs: SSMP/Resource/save-data.json (what SSMP maps today) and a TSV of the PlayerData fields of the game DLL
("name<TAB>type", dump it with Mono.Cecil from Assembly-CSharp.dll, never commit the DLL or decompiled code).
Usage: classify_save_fields.py <save-data.json> <playerdata-fields.tsv> <out-dir>   (out-dir = docs/design)
Classes: world (host authoritative), personal (never synced), unsure (needs an owner decision).
"""
import csv, json, re, sys, collections

save_json, fields_tsv, out_dir = sys.argv[1:4]
sd = json.load(open(save_json, encoding='utf-8-sig'))
dll = dict(l.rstrip('\n').split('\t') for l in open(fields_tsv))
short = lambda t: {'System.Boolean': 'bool', 'System.Int32': 'int', 'System.String': 'string', 'System.Single': 'float'}.get(t, t.split('.')[-1])

# ---------------------------------------------------------------- PlayerData
def S(*names): return set(names)

EXACT = {}  # name -> (class, category, reason)
def put(cls, cat, reason, names):
    for n in names.split():
        EXACT[n] = (cls, cat, reason)

# --- personal: abilities, stats, currency, inventory
put('personal', 'ability', 'ability/skill pickup, each player must obtain it', '''hasBrolly hasChargeSlash hasDash hasDoubleJump hasHarpoonDash hasNeedleThrow hasNeedolin
 hasNeedolinMemoryPowerup hasParry hasSilkBomb hasSilkBossNeedle hasSilkCharge hasSilkSpecial hasSuperJump hasThreadSphere
 hasWalljump hasQuill hasJournal hasGodfinder hasKilled attunement attunementLevel silkSpecialLevel nailUpgrades nailRange
 ToolKitUpgrades ToolPouchUpgrades UnlockedExtraBlueSlot UnlockedExtraYellowSlot IsSilkSpoolBroken LightningToolToggle''')
put('personal', 'stats', 'player stat / resource', '''health healthBlue maxHealth maxHealthBase prevHealth heartPieces silk silkMax silkRegenMax
 silkSpoolParts beamDamage playTime completionPercentage previousDarkness''')
put('personal', 'currency', 'currency / currency store', '''geo ShellShards TempGeoStore TempShellShardStore PinGalleryWallet
 HeroCorpseMoneyPool rosaryThievesInBank rosaryThievesInUnder07 rosaryThievesLeftBank tookRestroomRosaries''')
put('personal', 'inventory', 'inventory/collection data', '''Tools ToolEquips ExtraToolEquips ToolLiquids Collectables Relics MateriumCollected
 MementosDeposited DeskPlacedLibrarianList DeskPlacedRelicList CollectedCommonSpine mossBerryValueList GrubFarmerMimicValueList
 CrawbellCurrency CrawbellCurrencyCaps PreMemoryState StoryEvents EnemyJournalKillData QuestCompletionData QuestRumourData
 SteelQuestSpots CompletedEndings LastCompletedEnding''')
put('personal', 'mode', 'save-identity / meta value of the player\'s own save', '''version date profileID LastSetFieldName RevisionBreak
 isFirstGame betaEnd openingCreditsPlayed completedTutorial enteredTutorialFirstTime entered_Tut01b mapKeyPref''')
put('personal', 'cheat', 'cheat/debug field, not synced (Sync:false)', 'infiniteAirJump isInvincible')
put('personal', 'respawn', 'respawn point / current position of the player', '''respawnMarkerName respawnScene respawnType hazardRespawnFacing
 atBench currentArea mapZone environmentType extraRestZone dreamReturnScene bossReturnEntryGate HeroCorpseScene HeroCorpseType
 HeroCorpseMarkerGuid HeroDeathScenePos HeroDeathSceneSize CurrentCrestID PreviousCrestID currentInvPane promptFocus
 hasActivatedBellBench_unused''')
put('personal', 'map', 'map exploration / map markers of the player', '''scenesVisited scenesMapped scenesEncounteredBench scenesEncounteredCocoon
 placedMarkers mapAllRooms mapUpdateQueued act3MapUpdated''')
put('personal', 'ui', 'UI/tutorial/"new" markers, per player', '''InvNailHasNew InvPaneHasNew JournalPaneHasNew QuestPaneHasNew ToolPaneHasNew
 showGeoUI showHealthUI queuedGodfinderIcon seenFocusTablet bindCutscenePlayed''')
put('personal', 'currency', 'gameplay mode flag of the own run', 'WasInPinChallenge WasInSceneRace')

# permadeath/boss rush: mode of a run
put('unsure', 'mode', 'run mode (steel soul / boss rush): host-wins would change the joiner\'s save mode; also ServerSaveData.IsSteelSoul wipe logic depends on it',
    'permadeathMode bossRushMode unlockedNewBossStatue unlockedBossScenes newDatTraitorLord currentBossSequence currentBossStatueCompletionKey bossStatueTargetLevel')

# --- world: acts and fast travel
put('world', 'act', 'story act / world-wide state of the world', '''blackThreadWorld act2Started act3_enclaveWakeSceneCompleted act3_wokeUp''')
put('world', 'fast_travel', 'bellway/ventrica/tube/lift/bell bench unlocked: fast travel network', '''UnlockedFastTravel UnlockedFastTravelTeleport UnlockedMelodyLift
 UnlockedDustCage hasActivatedBellBench FixedDustBellBench activatedStepsUpperBellbench skullKingBenchMended antBenchTrapDefused''')

NPC_PREFIX = re.compile(r'''^(Architect|Ballow|Belltown|BlueAssistant|BlueScientist|Bonebottom|BoneBottom|Caravan|Caretaker|Crest(Pre|Talked|Purpose|Upgrader)|
    CrowSummons|Declined|DustTraders|Fleas?(Games|Quest)|FleaGames|fleaGames|Forge(Daughter)|Gourmand|Green(Prince)|Halfway|Huntress|Librarian|MaskMaker|Mapper|mapper|Melody|
    Merchant|Mottled|Mushroom|Pilgrim(Stomper|sRest)|Pinsmith|Pinstress|pinstress|SeamstressAct|Seamstress|SethNpc|sethConvo|SnailShamans|SprintMaster|Steel(Sentinel)|Shakra|
    Troupe|WoodWitch|Woodwitch|garmond|gilly|grindle|grishkin|sherma|pilby|nuu|songChevalier|cityMerchant|caretaker|druid|church|Church|enclave|
    dicePilgrim|farmer_|grubFarm|halfway|mapperAway|marionettes|mort|pilgrimQuest|pilgrimRest|pilgrimFisher|pinGalleries|pinGallery|PinGallery|savedGrindle|savedPlinney|sawPlinney|
    seenPebb|seenPilby|scholarAcolytes|seenScholar|skullKing(Awake|Invaded|WillInvade)|slabCaptor|slabPrisoner|slabFly|slabCaptor|
    spinner|sprintMaster|swampMuckman|tamedGiantFlea|uncagedGiantFlea|vampireGnat(Deaths|Requested)|wokeGreyWarrior|trobbioCleanedUp|Hunter|hunter|
    learnedPilbyName|metLearned|metSherma|metSwamp|metGrub|metDruid|metDicePilgrim|metGarmond|metGatePilgrim|metGrindle|metMapper|metCaretaker|metAntQueenNPC|antQueenNPC|
    shermaConvo|shermaCaretaker|shermaCitadel|shermaEnclave|shermaHealer|shermaIn|shermaPos|shermaQuest|shermaSeen|shermaAt|shermaWoke|shermaWounded|
    boneBottom|bonebottom|bonegravePilgrimCrowds|bonetown(Crowd|Pilgrim|AspidBerry)|bonegraveAspidBerry|mosstownAspid|belltown(Crowd|Crowds)|
    caravan|Collector|collector|pilgrimGroup|pilgrimsRest|pilgrimRest|promisedFirstWish|SeenGrindle|SeenAntMerchant|SeenMort|tookGreymoor17Spool|
    pilgrimFisherPossessed|HeardBoneBottom|HeardMelody|ForgeDaughter|garmondEncounter|grubFarmer|GrubFarmer|SethJoined|SethNpc|seenBellBeast|
    PurchasedB|MetPilgrims|GotGourmand|GivenLibrarian|LastDive|ConductorWeaver|ShopkeeperQuest|ShamanRitual|Hornet|SteelSentinel|TroupeLeader|
    SpinnerDefeatedTimePassed|MortKept|mortKept)''', re.X)

PERSONAL_PATTERNS = [
    (r'^HasSeen', 'ui', 'tutorial/"has seen" popup flag'),
    (r'^(Has[A-Za-z]*Map|HasSlabMap|HasWardMap)$', 'map', 'bought/found map'),
    (r'^Has(Melody|BoundCrestUpgrader|SlabKey|StoredMemoryState)', 'inventory', 'item/unlock held by the player'),
    (r'^(hasMarker|hasPin|hasPinBench)', 'map', 'map pin/marker the player bought or placed'),
    (r'^memoryOrbs_', 'collectible', 'memory orb collectible'),
    (r'^(Collected|collected)', 'collectible', 'collected item/key'),
    (r'^(Purchased|purchased)', 'shop', 'shop purchase of this player'),
    (r'^(Met|met)[A-Z]', 'npc', 'NPC met / dialogue state'),
    (r'^(Seen|seen)[A-Z]', 'ui', 'cutscene/dialogue/tutorial seen flag'),
    (r'(Convo|Dlg|Talked|Mentioned|Offered|QuestReady|QuestOffered|Quest[A-Z]|Convo[0-9A-Za-z_]*)', 'npc', 'NPC dialogue or quest state'),
    (r'^(visited|entered|Entered)', 'map', 'area visited/entered (exploration)'),
    (r'^completedMemory_', 'collectible', 'memory completed -> crest/upgrade reward of the player'),
    (r'^(hasPin|HasPin)', 'map', 'map pin the player bought'),
]
WORLD_PATTERNS = [
    (r'^(D|d)efeated', 'boss', 'boss/enemy kill: shared, a boss killed by anyone stays dead'),
    (r'^Unlocked.*(Station|Tube)$', 'fast_travel', 'bellway/ventrica station or tube unlocked: fast travel'),
    (r'^bellShrine', 'fast_travel', 'bell shrine (bellway shrine) activated: fast travel'),
    (r'(?i)(_oneway|oneway|one_way)$|oneWay', 'gate', 'one-way wall opened'),
    (r'(?i)shortcut', 'gate', 'shortcut opened'),
    (r'(?i)^(opened|open)|opened|Opened$|_opened', 'gate', 'door/gate/passage opened'),
    (r'(?i)(break|broke|broken|explodeWall|ExplodeWall|_plat_destroyed|destroyed|collapse|caveIn|CavedIn)', 'breakable', 'breakable/destroyed/collapsed world object'),
    (r'(?i)(^|_)(gate|door)|gateOpen|_gate|bridge|elevator|lift|trapdoor|updraft|plat$|Plat$|Plat[A-Z]|wall', 'gate', 'gate/door/bridge/lift/platform state'),
    (r'(?i)(battleComplete|_battle|battleAdded|clearedOut|_enemiesReturn|enemiesReturn|returnReady|Battle$|ambush|ambushed)', 'arena', 'arena/battle/ambush state'),
    (r'(?i)(Woken|wokeLiftWeaver|wokeMossEvolver|wokeSongChevalier)', 'world_event', 'world creature/structure woken'),
    (r'^(fixer(Bridge|Statue)|bonePlazaOpened|BonePlazaOpened|greatBoneGateOpened)', 'gate', 'bridge/statue/gate repaired'),
    (r'^(spinnerDefeated|skullKingKilled|skullKingDefeated|churchRhino|boneEastJailer|greymoor05_killedJailer|roofCrab|rockRoller|killedRoostingCrowman|churchRhinoKilled|didRhinoRuckus|rhinoRampageCompleted|rhinoRuckus)', 'boss', 'mini boss / world enemy killed'),
    (r'^(encountered)', 'boss', 'boss encounter flag; boss gating runs on the scene host with its flags, so it has to be consistent'),
]

def classify_pd(name, ty):
    if name in EXACT:
        c, cat, r = EXACT[name]; return c, cat, r
    for rx, cat, r in PERSONAL_PATTERNS[:3]:
        if re.search(rx, name): return 'personal', cat, r
    # exceptions that look like world patterns but are personal state
    if re.match(r'^(encounteredSilk|encounteredPharloomEdge|encounteredPharloomEdgeAct3|encounteredSurfaceEdge)$', name):
        return 'unsure', 'story', 'area/story intro encounter flag: host intro vs. the joiner\'s first-time prompt'
    if re.match(r'^(Seen|seen|Met|met|Heard)', name) and not name.startswith('SeenLastJudgeGateOpen'):
        return 'personal', 'ui', 'dialogue/cutscene/NPC seen flag'
    for rx, cat, r in WORLD_PATTERNS[:1]:
        if re.search(rx, name): return 'world', cat, r
    if NPC_PREFIX.match(name) and not re.search(r'(?i)^(gate|door)', name):
        return 'personal', 'npc', 'NPC/quest/dialogue/shop state'
    if re.match(r'^(bayTownGreeter_|bayShopkeep_|BayMansionAttendant|smeebug|tavern|Tavern|Boatbug|BoatBug|Bay(Boatbug|Submersible)|bayTown)', name) and name not in ('BayTownAssaultIsActive',):
        return 'personal', 'npc', 'DLC (Bay) NPC/dialogue/quest/minigame state'
    for rx, cat, r in PERSONAL_PATTERNS[3:]:
        if re.search(rx, name): return 'personal', cat, r
    for rx, cat, r in WORLD_PATTERNS[1:]:
        if re.search(rx, name): return 'world', cat, r
    return 'unsure', 'unclassified', 'no rule matched, needs a manual decision'



# --- manual overrides after reviewing the pattern results (name -> class, category, reason)
OVERRIDE = {}
def ov(cls, cat, reason, names):
    for n in names.split(): OVERRIDE[n] = (cls, cat, reason)

# world: kills / events / gates that the name rules saw as NPC state
ov('world', 'boss', 'boss or world enemy killed', 'churchRhinoKilled churchRhinoBlackThreadCorpse garmondBlackThreadDefeated wokeGreyWarrior spinnerDefeated dicePilgrimDefeated ant02GuardDefeated bonegraveRosaryPilgrimDefeated EncounteredBonetownBoss EncounteredSummonedSaviour EncounteredLostLace wardBossEncountered wardBossDefeated tormentedTrobbioLurking')
ov('world', 'gate', 'door/gate/passage state', 'PilgrimsRestDoorBroken bonegraveOpen rhinoChurchUnlocked hitCrowCourtSwitch slab_03_rubbishCleared splinterQueenSproutCut')
ov('world', 'arena', 'arena / enemy respawn state: enemy logic runs on the scene host', 'creaturesReturnedToBone10 enemyGroupAnt04 aspid06_cloverStagsReturned aspid07_cloverStagsReturned aspid_04b_wildlifeReturned silkFarmBattle1_complete silkFarmAbyssCoresCleared thievesReturnedToShadow28 coralDrillerSoloReady under07_heavyWorkerReturned citadel_encounteredFencers cog7_automaton_defeated cog7_automatonRepairing cog7_automatonRepairingComplete shellwoodSlabflyDefeated lavaSpittersEmerge garmondWillAidInForumBattle garmondAidForumBattle cloverDancerRegrowth tinyBroodMotherAppeared hunterInfestationBoneForest swampMuckmanTallInvades')
ov('world', 'world_event', 'world-wide scripted event / area state', 'greymoor_05_centipedeArrives song05MarchGroupReady bellCentipedeAppeared splinterQueenSproutTimer splinterQueenSproutGrewLarge whiteCloverPos greyWarriorDeathX laceCorpseScaleX laceCorpsePosX laceCorpseAddedEffects flowerQueenHeartAppeared coralKingHeartAppeared skullKingAwake skullKingWillInvade skullKingInvaded collectorEggsHatched')
ov('world', 'fast_travel', 'fast travel network (bellway / lift / bell shrine)', 'UnlockedBaySubmersible BaySubmersibleDidFirstTravel DiscoveredLocation_Reef DiscoveredLocation_Blue DiscoveredLocation_Raft DiscoveredLocation_Fort DiscoveredLocation_Mansion DiscoveredLocation_DeepCave DiscoveredLocation_Pillars DiscoveredLocation_Armada DiscoveredLocations')
ov('world', 'act', 'story act / DLC story progress of the world', 'bayIntroSequenceCompleted BayTownAssaultIsActive armadaDepartedFort bayHugeGullAttackingTavern bayHugeGullChasedFromTavern hugeGullPlumeState bayPirateBossFinalEncountered shadow23_rosaryPilgrimAppeared')
ov('world', 'boss', 'DLC final boss (Captain Blueblood) defeat marker: the x position of the kill, 0 until defeated; set once, host wins', 'bayPirateBossDefeated_posX')
ov('world', 'gate', 'bay area gate/shortcut/platform state', 'Bay_Fort_06_shortcut_progress SubmersibleInstalledShells')
ov('world', 'gate', 'the cell of the ferry beetle in Bay_Fort_11 is opened, it is free for the bay', 'BoatbugReturned')

# unsure: need an owner decision
ov('unsure', 'story', 'story cutscene / area-intro flag: world-like, but replaying it for the joiner may be wanted', 'encounteredSilk encounteredPharloomEdge encounteredPharloomEdgeAct3 encounteredSurfaceEdge muchTimePassed completedAbyssAscent CompletedRedMemory summonedLakeOrbs UnlockSilkFinalCutscene')
ov('unsure', 'story', 'world progress that is also a personal reward trigger', 'citadelHalfwayComplete shellGravePopulated gotPastDockSpearThrower GrowstoneState GrowstoneTimer CrawbellInstalled CrawbellTimer CrawbellCrawsInside bankOpened hasActivatedBellBench antMerchantKilled CrowCourtInSession FastTravelNPCLocation')
ov('personal', 'arrival', 'own crash landing into Greymoor: a shared flag launches the next player with nothing to catch her', 'crashingIntoGreymoor crashedIntoGreymoor')
ov('personal', 'collectible', 'item the player holds', 'IsPinGallerySetup gotPickledRoachEgg upgradedSeafarerCrest ToolLiquidsOverride')
ov('world', 'world_event', 'world event', 'roachkeeperChefCorpsePrepared')
ov('personal', 'ui', 'a creature seen once, no fight behind it: everybody sees it', 'encounteredVampireGnat_07 encounteredWhiteCloverstagMid')
ov('personal', 'transient', 'transient state', 'BaySubEnteredFromScene')
ov('unsure', 'mode', 'run mode / boss statue state: host wins would change the joiner\'s save mode', 'permadeathMode bossRushMode unlockedNewBossStatue unlockedBossScenes newDatTraitorLord currentBossSequence currentBossStatueCompletionKey bossStatueTargetLevel')

SAVED_FLEAS = 'Bone_06 Dock_16 Bone_East_05 Bone_East_17b Ant_03 Greymoor_15b Greymoor_06 Shellwood_03 Bone_East_10_Church Coral_35 Dust_12 Dust_09 Belltown_04 Crawl_06 Slab_Cell Shadow_28 Dock_03d Under_23 Shadow_10 Song_14 Coral_24 Peak_05c Library_09 Song_11 Library_01 Under_21 Slab_06'.split()
# Fleas are world objects and The Lost Fleas is a shared wish (quest-audit.md): every flag its counter reads
ov('world', 'world_event', 'a flea that was rescued is rescued for everybody (shared wish)', ' '.join(f'SavedFlea_{s}' for s in SAVED_FLEAS) + ' CaravanLechSaved CaravanLechReturnedToCaravan MetTroupeHunterWild tamedGiantFlea uncagedGiantFlea')

# personal that the name rules put elsewhere
ov('personal', 'transient', 'transient/respawn state of the player', 'tempRespawnScene tempRespawnMarker tempRespawnType nonLethalRespawnScene nonLethalRespawnMarker nonLethalRespawnType hazardRespawnLocation lastMarker disablePause disableSaveQuit disableInventory isInventoryOpen disableSilkAbilities IsCurrentCrestTemp travelling nextScene IsTeleporting')
ov('personal', 'collectible', 'collectible / reward the player picks up himself', 'broodMotherEyeCollected tookGreymoor17Spool PickedUpCrowMemento pickedUpLightningBulb MaggotCharmHits FleasCollectedTargetOrder silkParts hasLavaLure HasLocketLure LinecasterToolState damagedBlue damagedPurple completedLavaChallenge CompletedWeaveSprintChallenge CompletedWeaveSprintChallengeMax completedSuperJumpSequence ConstructedMaterium ConstructedFarsight soulSnareReady QuillState cloakOdour_slabFly')
ov('personal', 'collectible', 'crest chapel closes after the player completed the memory (crest reward is personal)', 'chapelClosed_reaper chapelClosed_wanderer chapelClosed_beast chapelClosed_witch chapelClosed_toolmaster chapelClosed_shaman')
ov('personal', 'npc', 'NPC story state', 'sethRevived sethLeftShellwood laceLeftDocks laceMeetCitadel leftTheGrandForum FreedCaravanSpider EnclaveStatePilgrimSmall EnclaveStateNPCShortHorned EnclaveStateNPCTall EnclaveStateNPCStandard EnclaveState_songKnightFan FisherWalkerTimer FisherWalkerDirection FisherWalkerIdleTimeLeft pilbyKilled MelodyLiftCanReturn spinnerEncounter ShakraFinalQuestAppear')
ov('personal', 'map', 'exploration / seen flag', 'fullyEnteredVerdania greymoor_10_entered previouslyVisitedGreymoor_05 didPilgrimIntroScene AbyssBellSeenDocks AbyssBellSeenDocksRepaired SatAtBenchAfterAbyssEscape blueWhale_encountered allowVampireGnatInAltLoc VampireGnatDefeatedBeforeCaravanArrived VampireGnatCorpseOnCaravan VampireGnatCorpseInWater littleCrabsAppeared aspid_16_relic')
ov('personal', 'maze', 'mistmaze navigation state of the player (labyrinth is per player)', 'MazeEntranceScene MazeEntranceDoor MazeEntranceInitialScene MazeEntranceInitialDoor PreviousMazeTargetDoor PreviousMazeScene PreviousMazeDoor CorrectMazeDoorsEntered IncorrectMazeDoorsEntered DidEnterPreviousMazeDoor')
ov('personal', 'collectible', 'curse quest progress of the player', 'CurseKilledFlyBoneEast CurseKilledFlyGreymoor CurseKilledFlyShellwood CurseKilledFlySwamp gainedCurse')
ov('personal', 'map', 'map data of the player', 'PlacedMarkersIsolatedSceneGroups DeskPlacedReelbugList DeskPlacedMementoList ReelbugsDeposited')

RECOMMEND = {
    'permadeathMode': ('personal', 'a save keeps its own mode; the host\'s mode must not overwrite the joiner\'s Steel Soul/normal save'),
    'bossRushMode': ('personal', 'same as permadeathMode'),
    'unlockedNewBossStatue': ('personal', 'boss statue (boss gallery) unlock is a personal reward'),
    'unlockedBossScenes': ('personal', 'boss gallery scene list is per player'),
    'newDatTraitorLord': ('personal', 'legacy Hollow Knight field, unused'),
    'currentBossSequence': ('personal', 'boss gallery run state'),
    'currentBossStatueCompletionKey': ('personal', 'boss gallery run state'),
    'bossStatueTargetLevel': ('personal', 'boss gallery run state'),
    'hasActivatedBellBench': ('world', 'bell bench network is fast travel; verify what sets it'),
    'encounteredSilk': ('personal', 'intro cutscene seen flag'), 'encounteredPharloomEdge': ('personal', 'area intro'),
    'encounteredPharloomEdgeAct3': ('personal', 'area intro'), 'encounteredSurfaceEdge': ('personal', 'area intro'),
    'muchTimePassed': ('world', 'time-passed story flag read by many NPC FSMs'),
    'completedAbyssAscent': ('world', 'story event of the Abyss escape; part of act progression'),
    'CompletedRedMemory': ('world', 'story event; gates Act 3 content (ant queen)'),
    'summonedLakeOrbs': ('world', 'world event'),
    'UnlockSilkFinalCutscene': ('personal', 'cutscene unlock'),
    'citadelHalfwayComplete': ('world', 'area story completion'),
    'shellGravePopulated': ('world', 'area population flag'),
    'antMerchantKilled': ('world', 'NPC killed: removes the shop for everyone in the host world; shop state personal'),
    'gotPastDockSpearThrower': ('world', 'enemy/encounter gating'),
    'GrowstoneState': ('world', 'world growth state'), 'GrowstoneTimer': ('world', 'world growth timer'),
    'CrawbellInstalled': ('world', 'installed world object'), 'CrawbellTimer': ('world', 'timer of installed object'),
    'CrawbellCrawsInside': ('world', 'state of installed object'),
    'bankOpened': ('world', 'bank room opened'),
    'CrowCourtInSession': ('world', 'world event'),
    'FastTravelNPCLocation': ('world', 'location of the bellway NPC network'),
}


# ---------------------------------------------------------------- SceneData persistent items
# (kind, regex on the object name, class, category, reason). First match wins, per kind. "bool"/"int" apply to
# persistentBoolItems / persistentIntItems, "any" to both. Items without a match are world (default).
ITEM_RULES = [
 ('any', r'^(Collectable Item|Collectable Item Pickup|Ladybug Craft Pickup|Lantern Item|Nectar Pickup|moss_berry_fruit|tool_metal_deposit|Heart Piece|Silk Spool|Pilgrim Chest)', 'personal', 'pickup', 'CollectableItemPickup / item lying in the world: collectible, each player picks it up'),
 ('any', r'(^|[ _])(Chest)$|^(Ant Chest|Bone Chest|City Shard Chest|Chest)\b', 'personal', 'pickup', 'treasure chest: contents are collectibles'),
 ('any', r'^(Geo (Small|Med|Big|Large)[A-Za-z ]*Persistent|Shell Shard 0\d Persistent)', 'personal', 'currency', 'CurrencyObject (geo/shell shard) pickup'),
 ('any', r'(?i)rosary_|_rosary|rosary string|scissor_string|ant_item_string|ant_shell_shard_string|^Shell Shard Fossil|^Shell Fossil Mimic|^Song Shard|Hero Treadmill Rosaries|rosary_cache|rosary_bucket|rosary_shrine', 'personal', 'currency', 'rosary string / shell shard fossil / rosary cache (RosaryCache, CurrencyObject sources): currency, personal'),
 ('any', r'(?i)^(thread_memory|Memory Orb|Memory Group|Needolin Memory)', 'personal', 'collectible', 'memory orb / needolin memory collectible'),
 ('any', r'(?i)remasker|^Secret Mask|^Unmasker|Secret Sound Region|Col_Glow|glow_rim|^Reminder |^Interact Reminder|^Hornet Hint Dlg|^Inspect Region|^Power Chamber Read|^Chef_Meat_React|^Tension Tone', 'personal', 'visual', 'Remasker/Unmasker/hint/reminder: per-player visual reveal or prompt state'),
 ('any', r'^(Silk Grub (Small|Large) Cocoon|Silkcatcher Plant|Silkfly Ambient|Clover_Silk_Pod|Health Cocoon|Silk Spool|Bell Shrine Silk|Toll_machine_silk_ration)', 'personal', 'silk', 'SilkGrubCocoon / SilkcatcherPlant / HealthCocoon / silk machine: silk or item drop, personal'),
 ('any', r'^(Re-Entry Pickup|Return Pickup|Rosary Cannon Pickup|Sack Corpse Pickup|Shell Shard Collectable Item|library_glass_heart_piece|BayFortMemoryLocket)', 'personal', 'pickup', 'collectible under its own name: each player picks it up'),
 ('any', r'^(barnacle_shell_net_break|barnacle_barrel_break|Bay Shard Barrel|junk_pile_break|ward_junk_pile_break|cog_junk_pile_break|sack_multi_breakable)', 'personal', 'loot_breakable', 'loot breakable (drops currency or silk): personal, decision D3'),
 ('any', r'^(break_spool_|Breakable Hang Sack|Breakable Restaurant Sack|sack_breakable|GG_Breakable_Junk_Pile)', 'personal', 'loot_breakable', 'loot breakable (drops currency): personal, decision D3; the runtime probe checks the Breakable drop fields'),
 ('any', r'(?i)craw_court_summons_pin', 'personal', 'pin', 'map/notice pin: personal (D3)'),
 ('any', r'(?i)^(Weakness Scene|Weakness Cog Drop Scene|Wake Scene|Abyss Dive Cutscene|door_wakeInMemory)', 'personal', 'cutscene', 'cutscene/one-shot scene trigger: personal (D3)'),
 ('any', r'(?i)NPC|^Gilly$|^Caravan |^Seth |^Garmond (Aid|Sleep)|^Mapper |^Sherma|^Green Prince|^Thief |^Courier|^Fixer|^HH |^Enclave |^Belltown |^Snail Shamans|^Dust Traders|^Churchkeeper|^Library Statue|^Pin Pilgrim|^Pin Challenge|^Ballow|^Forge Worker|^Sprintmaster|^Generic Pilgrim|^Bellway Pilgrim|^Thread Spinner|^Caravan Troup|^Understore Large Worker', 'personal', 'npc', 'NPC dialogue / shop / position state (BasicNPC, RandomSpeechNPC, ThreadSpinner)'),
 ('bool', r'(?i)^(Battle Scene|Battle Scene [A-Za-z]+)$', 'world', 'arena', 'BattleScene: arena completed (boss/arena gate)'),
 ('bool', r'(?i)^Black_Thread_Core|^black_thread_impacter|^pustule_set', 'world', 'black_thread', 'BlackThreadCore / impacter / pustules: Act 3 world state'),
 ('any', r'(?i)lever|plate|gate|door|wall|bridge|lift|trapdoor|plat\b|plat_|_plat|Plat$|cage|crank|ladder|propeller|shortcut|switch|vent|hatch|boulder|bell_toll_machine|Bellshrine Sequence|Sequence|Lock|Receptacle|Collapser|Collapse|explode|Breakable|break|smash|drop', 'world', 'gate', 'lever/gate/door/wall/bridge/lift/platform/breakable/puzzle: world'),
]
ITEM_DEFAULT = ('world', 'default', 'no personal pattern matched: enemies (HealthManager persistent kill flag, enemy logic runs on the scene host), traps and other world objects')

def classify_item(kind, id_):
    for k, rx, cls, cat, reason in ITEM_RULES:
        if k in ('any', kind) and re.search(rx, id_):
            return cls, cat, reason, rx
    return ITEM_DEFAULT + (None,)

def items():
    out = []
    for kind, key in (('bool', 'persistentBoolItems'), ('int', 'persistentIntItems')):
        for e in sd[key]:
            k = e['Key']
            cls, cat, reason, rx = classify_item(kind, k['id'])
            if cls == 'unsure': cls = 'personal'   # owner decision D3: loot breakables, pins, cutscene triggers
            out.append((kind, k['sceneName'], k['id'], cls, cat, reason))
    for e in sd['geoRocks']:
        k = e['Key']
        out.append(('geoRock', k['sceneName'], k['id'], 'personal', 'currency',
                    'GeoRock: currency source (hits left); personal like the other geo/rosary sources'))
    return out

def write_outputs(rows):
    its = items()
    c = collections.Counter(r['class'] for r in rows if r['inSaveData'])
    cn = collections.Counter(r['class'] for r in rows if not r['inSaveData'])
    cu = collections.Counter(r['recommend'] for r in rows if r['class'] == 'unsure')
    cc = collections.Counter(f"{r['class']}/{r['category']}" for r in rows if r['inSaveData'])
    cm = collections.Counter(r['merge'] for r in rows if r['class'] == 'world')
    ci = collections.Counter(i[3] for i in its)
    ccat = collections.Counter((i[3], i[4]) for i in its)
    rules = []
    for k, rx, cls, cat, reason in ITEM_RULES:
        rules.append({'kind': k, 'idRegex': rx, 'class': cls, 'category': cat, 'reason': reason,
                      'matchedItems': sum(1 for i in its if i[3] == cls and i[4] == cat and (k == 'any' or i[0] == k) and re.search(rx, i[2]))})
    doc = {
        'gameBuild': '1.1.33404',
        'classes': {'world': 'host authoritative while connected, merged into the joiner save (OR / increase)',
                    'personal': 'never synced, never overwritten by the host',
                    'unsure': 'no longer used: all former unsure rows were decided (D1/D3/D5/D9), see the decision column'},
        'summary': {'playerDataInSaveData': dict(c), 'playerDataTotalInGame': len(rows),
                    'playerDataNotInSaveData': dict(cn), 'unsureRecommendations': dict(cu), 'playerDataByCategory': dict(sorted(cc.items())), 'worldMergeRules': dict(cm),
                    'sceneItems': dict(ci), 'sceneItemsByCategory': {f'{a}/{b}': n for (a, b), n in sorted(ccat.items())}},
        'playerData': rows,
        'sceneItemRules': rules,
        'sceneItemDefault': {'class': ITEM_DEFAULT[0], 'category': ITEM_DEFAULT[1], 'reason': ITEM_DEFAULT[2],
                             'matchedItems': sum(1 for i in its if i[4] == 'default')},
    }
    # one row per line keeps the file diffable
    with open(out_dir + '/save-field-classes.json', 'w') as f:
        f.write('{\n')
        keys = list(doc)
        for n, k in enumerate(keys):
            sep = ',\n' if n < len(keys) - 1 else '\n'
            if k in ('playerData', 'sceneItemRules'):
                f.write(f' "{k}": [\n' + ',\n'.join('  ' + json.dumps(r) for r in doc[k]) + '\n ]' + sep)
            else:
                f.write(f' "{k}": ' + json.dumps(doc[k], indent=1).replace('\n', '\n ') + sep)
        f.write('}\n')
    with open(out_dir + '/save-item-classes.csv', 'w', newline='') as f:
        w = csv.writer(f); w.writerow(['kind', 'scene', 'id', 'class', 'category'])
        for i in sorted(its, key=lambda x: (x[1], x[2], x[0])): w.writerow(i[:5])
    print(json.dumps(doc['summary'], indent=1))

# D1 (decided): the story bundle. World while connected; at save time the whole bundle is merged into the joiner's
# save together (all-or-nothing, setting "adopt host's story progress") or not at all (default). Names are taken from the
# PlayerData fields of build 1.1.33404; the act-gate boss list is a candidate list that the harness confirms by logging
# which flags flip together with act2Started/blackThreadWorld (see docs).
STORY_BUNDLE = '''blackThreadWorld act2Started act3_wokeUp act3_enclaveWakeSceneCompleted
 completedAbyssAscent CompletedRedMemory completedCog10_abyssBattle EncounteredLostLace
 encounteredSilk encounteredPharloomEdgeAct3
 encounteredLastJudge defeatedLastJudge encounteredPhantom defeatedPhantom
 encounteredLaceTower defeatedLaceTower'''.split()

# Transient state (timers, float counters, per-tick enemy counters, toggling flags): changes every few seconds in a
# running world, so it is never synced (host-authoritative world = durable progress only). It stays in each player's own
# save. Applied after the D9 decisions.
TRANSIENT = S('CrawbellTimer', 'GrowstoneTimer', 'splinterQueenSproutTimer', 'CrawbellCrawsInside', 'enemyGroupAnt04')

# Float markers that are written once when a world event happens (0 = not yet): the DLC final boss defeat marker holds the
# x position of the kill. Set once, host wins when both sides have a value (a position has no meaningful max).
SET_ONCE = ['bayPirateBossDefeated_posX', 'greyWarriorDeathX', 'laceCorpsePosX', 'laceCorpseScaleX']

def merge_rule(row):
    """How the joiner's own save is merged with the session value when saving (world rows only)."""
    if row['class'] != 'world': return None
    if row.get('storyBundle'): return 'bundle'   # decision D1: all-or-nothing with the other story bundle keys
    t = row['type']
    if row['name'] == 'FastTravelNPCLocation': return 'free'  # one Bell Beast: whoever calls or rides moves her
    if t == 'bool': return 'session' if row['category'] in ('arena', 'world_event') else 'or'
    if t == 'int' or t == 'float' and row['name'] == 'Bay_Fort_06_shortcut_progress': return 'max'
    if t == 'float' and row['name'] in SET_ONCE: return 'setonce'
    if t == 'FastTravelLocationData': return 'union'
    if t in ('String[]', 'List`1', 'HashSet`1') or t.endswith('>'): return 'union'
    return 'session'

def main():
    rows = []
    pdprops = sd['playerData']
    for name, ty in dll.items():
        cls, cat, reason = classify_pd(name, ty)
        if name in OVERRIDE: cls, cat, reason = OVERRIDE[name]
        p = pdprops.get(name)
        rec = RECOMMEND.get(name) if cls == 'unsure' else None
        rows.append({'name': name, 'type': short(ty), 'class': cls, 'category': cat, 'reason': reason,
                     'merge': None, 'recommend': rec[0] if rec else None, 'recommendReason': rec[1] if rec else None,
                     'inSaveData': p is not None,
                     'currentSyncType': p['SyncType'] if p else None,
                     'currentSync': p['Sync'] if p else None})
    for r in rows:
        r['decision'] = None
        if r['class'] == 'unsure':   # owner decisions D5/D9: take the recommendation
            r['class'] = r['recommend'] or 'personal'
            r['decision'] = 'D5' if r['category'] == 'mode' else 'D9'
        if r['name'] in TRANSIENT:
            r['class'] = 'personal'; r['category'] = 'transient'
            r['reason'] = 'transient state (timer / counter / toggling flag), never synced'
            r['decision'] = 'transient'
        if r['name'] in STORY_BUNDLE:
            r['class'] = 'world'; r['storyBundle'] = True; r['decision'] = 'D1'
            if r['category'] in ('story', 'unclassified'): r['category'] = 'act'
        else:
            r['storyBundle'] = False
        r['merge'] = merge_rule(r)
    return rows

if __name__ == '__main__':
    rows = main()
    write_outputs(rows)
