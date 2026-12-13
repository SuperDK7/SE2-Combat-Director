namespace SE2CombatDirectorBridge;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Keen.Game2.Simulation.GameSystems.AI;
using Keen.Game2.Simulation.GameSystems.AI.NPC;
using Keen.Game2.Simulation.GameSystems.AI.NPC.Dialog;
using Keen.Game2.Simulation.GameSystems.GameTimes;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Gravity;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Characters.BackpackMalfunction;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.VRage.AI.BehaviorTree.Blackboard;
using Keen.VRage.AI.BehaviorTree.Components;
using Keen.VRage.AI.Perception;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Voxels.Components;
using SE2CombatDirector.Contracts;
using SE2CombatDirector.Contracts.Profiles;

/// <summary>
/// Verified Space Engineers 2 vanilla definition GUIDs and shared game-thread helper methods
/// used across Phase 2 definition patchers and runtime controllers.
/// </summary>
internal static class Se2DefinitionHelper
{
    internal static class VanillaGuids
    {
        // Player stats
        public static readonly Guid PlayerHealthStat = new("3a40976e-7f57-46ea-a1a3-4d8124722e04");
        public static readonly Guid HydrogenStat = new("fec470a5-43de-4c0d-a712-1bcffd731373");
        public static readonly Guid OxygenStat = new("c162f32f-75ab-4d17-8a49-696dc6caf1ff");
        public static readonly Guid EnergyStat = new("675206d7-7a7a-445c-946c-e0a74bbcd862");

        // Character & NPC health stats
        public static readonly Guid RenegadeHealthStat = new("73431543-ca95-4e95-93bb-58144c3c8602");
        public static readonly Guid BoatmanHealthStat = new("425a2423-9e02-4bdd-b2e2-0e5e39f2571f");

        // Damage types
        public static readonly Guid PlayerCharacterDamage = new("a28e367b-9919-4601-99f6-d333fcbdb0ba");
        public static readonly Guid PlayerCharacterCritDamage = new("086749bf-91d2-4089-b62e-71764eb54fc2");
        public static readonly Guid NpcCharacterDamage = new("798fe06a-94c8-4b50-9732-c7e957941646");
        public static readonly Guid NpcCharacterCritDamage = new("b10eb750-79e5-4393-84d7-55a535184fa2");

        // Projectiles & weapons
        public static readonly Guid ProjectileRifle = new("12953d5b-2c87-4f9b-8375-edbe4b25fbdb");
        public static readonly Guid ProjectilePistol = new("5aff4bea-667c-478f-81ab-e72bbb38c97b");
        public static readonly Guid ProjectileRocketLauncher = new("e080664d-8ad4-4c2a-ace0-6ce53dc503c1");
        public static readonly Guid RocketExplosion = new("0c9bc035-c704-4793-b8d1-69f005423604");
        public static readonly Guid Warhead250Explosion = new("e17de747-821c-419d-913f-d396302c2a12");
        public static readonly Guid Warhead250ServerComposition = new("369adcdc-cae9-4910-9deb-db895f7c550c");
        public static readonly Guid Reactor750Explosion = new("c055a0d5-f32b-4b57-a838-117b01e7ca3d");
        public static readonly Guid RifleGunTool = new("15598221-dc91-4fd4-9a16-9fb00c9bb90b");
        public static readonly Guid GunCameraAds = new("84f771be-af7e-4fcf-8502-0f62553afece");
        public static readonly Guid SocialIndicator = new("5017917f-78cb-4896-a3ac-0c3102680da5");
        public static readonly Guid CharacterMovement = new("eddb2647-ddb7-447f-92c3-502f37141260");
        public static readonly Guid RifleServerPrefab = new("eb2e3c27-2542-4274-adfc-a1c82dab9b47");
        public static readonly Guid RocketLauncherServerPrefab = new("a2b476b8-6a2c-4df9-b200-96b81785a8ff");
        public static readonly Guid RocketLauncherGunTool = new("4f74a415-652c-4142-90dc-4431e7d821a2");
        public static readonly Guid RocketLauncherAmmoItem = new("248b2687-a9c6-4806-8c55-d0fe4ba65784");
        public static readonly Guid RifleWeaponItem = new("759a8207-9953-4b2d-bd78-8ec3d2e6fe8c");
        public static readonly Guid PistolWeaponItem = new("054a0637-0129-4009-a223-8fa95a74ddb0");
        public static readonly Guid PistolAmmoItem = new("00bbce06-a2f3-4ab4-96ed-cb29e76f94ba");
        public static readonly Guid RocketLauncherWeaponItem = new("081f7c14-9d34-4552-9fae-27600e9311eb");

        // Camera Observer & GPS Marker Config
        public static readonly Guid CameraObserverDef = new("60baa8b2-89b4-4e10-a4c4-81d82ecb6fa3");
        public static readonly Guid GpsMarkersConfig = new("ab128087-07a3-4360-aad3-ef5ad65f59f8");
        public static readonly Guid PlayerMadeGpsMarkerType = new("d648e558-2e34-4b80-9d58-5bd678c4db18");

        // Friendly SPERA & Female NPC Prefabs (Phase 7)
        public static readonly Guid SperaFemaleNpcPrefab = new("9b9a71cd-e73c-4df5-a59c-c3d24e5bc2b4");
        public static readonly Guid SperaMaleNpcPrefab = new("7b3e044c-73f8-43ff-9844-4815b6d8c27a");
        public static readonly Guid RenegadeFemalePrefab = new("0dd5cd77-d5fa-4fbc-9e77-a3d62a0f5797");
        public static readonly Guid BoatmanFemalePrefab = new("132adb8a-7d7f-467f-ab71-b49239b11c98");

        // Character Suit Headlights Stats (0 = Off, 1 = On)
        public static readonly Guid HeadLightsStat = new("b4de981d-1ed7-4603-95c8-e76f6281a928");
        public static readonly Guid HeadLightsAutoEnableStat = new("73b66f23-d596-474c-b481-2ca6a1458990");

        // Combat Music & NPC 3D Dialog/Bark Definitions
        public static readonly Guid CombatMusicConfig = new("e2a283cd-7836-4a60-8ea1-d62ef5cc78d5");
        public static readonly Guid CombatMusicPlaylist = new("ab68bd9f-3578-4604-a7af-21154a4e1ee9");
        public static readonly Guid GenericNpcDialogDef = new("cde8f1df-dd32-4a00-9adc-f11624f89a9a");
        public static readonly Guid GenericNpcDialogEffectsDef = new("a1b9cdf4-d210-416c-9a89-cdde01670b25");

        // Planetary Ambiance Definitions (Phase 8 Wind-Only Pre-Ambush Silence)
        public static readonly Guid VerdureAmbianceAudio = new("89eb6d1a-e907-48d8-ae4f-2ad094cb667c");
        public static readonly Guid KemikAmbianceAudio = new("71cb20f4-998c-41c4-8d2f-58d5aae91cfe");

        // Verified *_Server.def PrefabDefinition GUIDs for GridBuilder (Phase 7)
        public static readonly Guid BlockArmorHeavyCube250 = new("d4915136-8884-4cf8-9480-f5c98a76c8cf");
        public static readonly Guid BlockArmorLightCube250 = new("2eacbbf2-d8fb-4a78-91dc-7b492517ef97");
        public static readonly Guid BlockArmorHeavyCorner250 = new("ee42eaa2-0387-4971-b585-464806977bcf");
        public static readonly Guid BlockArmorLightCorner250 = new("d4f0ddcf-cc82-4584-8def-4097bef9a387");
        public static readonly Guid BlockAntenna150 = new("a5936a12-7c60-4b15-8a78-09356c48c4cd");
        public static readonly Guid BlockAntenna1250 = new("7ef00d21-59c9-48ed-9c9d-056ca8c2b237");
        public static readonly Guid BlockBattery150 = new("7046873e-c9fe-408c-96c8-53a7f0e62bcd");
        public static readonly Guid BlockBattery250 = new("b22450b6-ad1d-4902-a768-f54adb49516f");
        public static readonly Guid BlockCargoContainer150 = new("a17bf3a3-8ffc-4543-925e-3c59ffb18c1b");
        public static readonly Guid BlockCargoContainer250 = new("51e6d0e7-6f67-4d22-8204-7b45453dbd1b");
        public static readonly Guid BlockSolarPanel500 = new("7bec322e-de2e-4e49-8dad-0947fc4ff014");
        public static readonly Guid BlockSolarPanel1000 = new("f3f194a2-4dc7-4b24-bdf1-30f910d1528c");
        public static readonly Guid BlockWindTurbine750 = new("de6aff74-bdb5-4c5a-924b-92553c620390");
        public static readonly Guid BlockControlSeat250 = new("a029b001-36b5-4508-b05b-0223662d91a5");
        public static readonly Guid BlockPassengerSeat150 = new("1df65476-693e-4cfe-87cf-563cab9bad2b");
        public static readonly Guid BlockSpotlight250 = new("b0f3d403-87d4-4202-9c2a-a47539f7fd02");
        public static readonly Guid BlockCornerLight50 = new("525eb219-0677-4035-93f9-73d11ae15e95");
        public static readonly Guid BlockInteriorTurret150 = new("5ac58356-45bf-4d3a-b082-5300d9c354fa");
        public static readonly Guid BlockGatlingTurret600 = new("400b1ac8-f294-435a-b09a-1c04cbadd2e5");
        public static readonly Guid BlockSound25 = new("dce3d51e-32e3-44b1-83d4-404a7811e17b");
        public static readonly Guid BlockSurvivalKit250 = new("5423f352-f93d-4368-8941-f20a07b40358");

        // Particles (smoke, arrival flare, flash spark, meltdown explosion, firewall & mushroom cloud)
        public static readonly Guid SmokeMediumV3Particle = new("211a8659-ce9a-43df-acf0-b9b7f78cde1e");
        public static readonly Guid SmokeLargeV3Particle = new("00c66317-6b35-4d2b-9dd1-6dedf28b147d");
        public static readonly Guid FireMediumV3Particle = new("75eef969-0ec5-4551-99ca-544fbff5de89");
        public static readonly Guid FireLargeV3Particle = new("21202bf6-7c7e-4e2f-b6f0-a687a6234a26");
        public static readonly Guid ConstructionSparkParticle = new("01e8797b-c0a8-4659-9d92-4b9efbf4cf25");
        public static readonly Guid ExplosionGenericParticle = new("b41e3b65-0919-4ff9-95b0-72c0ddad7409");
        public static readonly Guid FragExplosionParticle = new("221a01c7-2f43-4226-a753-a29514fa10be");
        public static readonly Guid MassiveExplosionParticle = new("4391c4ae-8536-4f15-99c3-d017433a7fe6");
        public static readonly Guid ExplosionVoxelV3Particle = new("86376315-5016-4202-9f7b-fddce5b5660a");
        public static readonly Guid VoxelExplosionParticle = new("7c892ac6-0d6b-4ae4-ba63-9b75716357d0");
        public static readonly Guid MeteorExplosionParticle = new("501388f3-a4bb-407a-823b-fd7ca4102583");
        public static readonly Guid MeteorSmokeV3Particle = new("2fe8aeaf-e027-481f-ad83-46dbded464a2");
        public static readonly Guid MeteorFireV3Particle = new("f0bf87f8-e638-459b-ade3-9317bf8fec48");

        // Weather server prefabs, modifier definitions & event definitions
        public static readonly Guid RainWeatherEventServer = new("649948d9-5cde-436f-bda5-a15b5040bf89");
        public static readonly Guid RainAcidWeatherEventServer = new("c2bfe3ae-1df1-43de-91fc-fbc53b8a47c7");
        public static readonly Guid SnowWeatherEventServer = new("a86c3ea1-b284-405a-90e7-468b693c4c80");
        public static readonly Guid SnowStormWeatherEventServer = new("7782a2fb-3522-45d1-b151-4ef25e668541");
        public static readonly Guid SnowStormNoDebrisWeatherEventServer = new("af03f8df-d7b3-4fc5-a0d9-88c5a94c9734");
        public static readonly Guid SandStormWeatherEventServer = new("216bf3d2-5ec1-4753-abbf-168fddaaf80a");
        public static readonly Guid SandStormNoPlantsWeatherEventServer = new("d1e9b263-0f86-42f5-9310-1d6b33e733ab");
        public static readonly Guid MeteorShowerWeatherEventServer = new("4b636df6-14d7-4ac8-9b57-b35586338d44");

        public static readonly Guid RainWeatherModifier = new("95784259-6d27-4b55-bff4-b1e406ee5688");
        public static readonly Guid DenseRainWeatherModifier = new("46c1dc79-071f-47df-82da-ec3ed192f4d2");
        public static readonly Guid RainAcidWeatherModifier = new("a1023e77-5be5-44d1-9914-8be009386890");
        public static readonly Guid SnowWeatherModifier = new("e6721237-6242-46bb-8a18-39ae8e62a7c6");
        public static readonly Guid SnowStormWeatherModifier = new("2d1cb61b-0277-4cd6-8c49-a3ca4e556f0f");
        public static readonly Guid SandStormWeatherModifier = new("6235d670-46eb-448b-80ed-3ef74b6aeeac");
        public static readonly Guid DenseSandStormWeatherModifier = new("e61ce22f-486b-4026-b594-056633fc2017");

        public static readonly Guid RainWeatherEventDef = new("15e486be-cd22-4805-8d8c-73d5126f4333");
        public static readonly Guid SandStormWeatherEventDef = new("ef2bddb2-44a0-4d60-872b-36e472a10f33");
        public static readonly Guid SnowStormWeatherEventDef = new("b20b0c9a-089a-4a8a-b693-38e75186f760");
        public static readonly Guid SnowWeatherEventDef = new("e591d9c4-1339-478f-932c-65e47a22e437");
        public static readonly Guid MeteorShowerWeatherEventDef = new("982b07e2-8f94-44db-bbc3-cdc1c72da57f");
        public static readonly Guid SandStormWindGeneratorDef = new("873e0247-99f9-45cf-87b9-41947fe0d3e2");
        public static readonly Guid SandStormCameraWeatherEffectsDef = new("4406374c-6ea6-4391-a5f3-3b0475db3c17");
        public static readonly Guid WeatherCameraShakeSettingsDef = new("82ac2e73-052c-49c8-af64-6f775be3e523");

        // Consumables & items
        public static readonly Guid ConsumableMedikitSmall = new("3042ad6b-e888-4ee0-9e04-bf7cf77afd4a");
        public static readonly Guid ConsumableJetpackFuelTank = new("e5554fdd-3bd3-4489-99a7-3fdbaeea3e8b");
        public static readonly Guid ConsumableSuitBattery = new("20e40fb1-92ba-47d5-9e15-4cc4353aa6c9");
        public static readonly Guid RifleAmmoItem = new("64ceb520-d2f0-433f-88fa-5ddc900b5f60");

        // AI perception, config & movement
        public static readonly Guid PerceptionProfile = new("eef3712d-27f4-4422-8fdd-fda61122c53e");
        public static readonly Guid AiControllerConfig = new("9f9ec302-396c-4d3f-9def-64a55709478a");
        public static readonly Guid AiMovement = new("17299a02-8896-4f8f-8b06-884a006a0077");

        // NPC definitions & targeting
        public static readonly Guid RenegadeNpcDef = new("aaab2ee5-b5ec-402f-ac22-40efe828a808");
        public static readonly Guid RenegadeTargeting = new("f9116236-0c26-4a3f-8e55-9218859fa5b0");
        public static readonly Guid BoatmanNpcDef = new("a5399142-5836-4970-89c6-ab7c8ec3504c");
        public static readonly Guid BoatmanTargeting = new("8eca5cff-0381-4830-b91d-5ae89a8b684c");
        public static readonly Guid FtueNpcDef = new("92c5fe01-cba3-4680-9975-7834a8e8c72d");
        public static readonly Guid FtueTargeting = new("7bd5051a-22d5-4c88-b029-2cd4e4f44215");
        public static readonly Guid GenericNpcDef = new("34f8f555-854f-4f9c-ab45-74c7089e5371");
        public static readonly Guid GenericTargeting = new("8b85fbfb-3769-43b0-be1b-2beb0403b984");

        // NPC prefabs & spawn tables
        public static readonly Guid RenegadeMalePrefab = new("f3f9fff0-e60e-4f76-b4ac-03e8759493ec");
        public static readonly Guid BoatmanMalePrefab = new("63038124-f2b2-4649-b3b6-234dd8186e3a");
        public static readonly Guid RenegadeColourVariants = new("43307846-5eae-4777-8f10-ae8bb38f0322");
        public static readonly Guid RenegadeMaleColourVariants = new("0823dda6-2e02-4064-a938-9d5b803e33be");
        public static readonly Guid RenegadeFemaleColourVariants = new("56649834-2877-4463-921f-5f5a91e13bdc");
        public static readonly Guid BoatmanColourVariants = new("a8c1243d-0775-4f79-87d7-17969c657cc0");
        public static readonly Guid BoatmanMaleColourVariants = new("84ae12b6-86ed-4227-a444-0a53df091b0e");
        public static readonly Guid BoatmanFemaleColourVariants = new("c65f9f96-b9f1-43b8-a791-66e357c52c39");
        public static readonly Guid BoatmanRenegadeColourVariants = new("5fa42bfd-1d89-4201-8d3f-cf6d802c0e31");

        // Behavior trees
        public static readonly Guid PatrolAndRestBt = new("eed52698-0074-4aaa-85b9-399b84a44921");
        public static readonly Guid StandardFightBt = new("a5a6036a-451e-49e0-abe5-c608091df9ad");
        public static readonly Guid StaticGuardBt = new("790f3c85-b5c6-4836-a675-d9a9bbb1d402");
        public static readonly Guid FtueNpcBarkDialog = new("7672f901-3683-48f6-9e83-123bea8d0382");
        public static readonly Guid AlertStateSubtreeBt = new("49fb8089-7ed4-4d80-ba79-b054b789e684");
        public static readonly Guid BoatmanPatrolAndRestBt = new("60a2887f-675c-4d62-b66a-4483d90fd63e");
        public static readonly Guid BoatmanAlertStateSubtreeBt = new("d9a3198d-7a34-4eea-a203-f06a30964415");
        public static readonly Guid TakingFireSubtreeBt = new("896bb5cc-8601-41db-989c-f805cc372b74");
        public static readonly Guid PeekAndShootSubtreeBt = new("42097a05-28a6-41bc-abd7-2131269dead4");
        public static readonly Guid ReloadAndShootSubtreeBt = new("37ebb192-d53c-4f47-aa06-42347e64415d");
        public static readonly Guid FindFiringLineSubtreeBt = new("025e72be-1970-4901-ab84-768507fa15ef");
        public static readonly Guid CautiousStateSubtreeBt = new("0f359587-ae49-4344-9b6f-16294a9b6beb");
        public static readonly Guid SelfPreservationBt = new("ae5da4b3-5855-4a0a-96a1-017a67684a3f");
        public static readonly Guid DashToCoverSubtreeBt = new("5650fafa-9945-4592-bc40-af851ef7f044");
        public static readonly Guid FireWhileMovingToCoverSubtreeBt = new("340ada24-ab47-4f29-b2f4-2ecc5e5ae163");
        public static readonly Guid CloseRangeFightSubtreeBt = new("8bd1f600-e80a-454d-a0de-6e38ae422d3a");

        // Loot
        public static readonly Guid NpcInventoryLootTable = new("43c8c11a-1ea1-4291-8cc6-c328c7a4dca5");
        public static readonly Guid NpcInventoryLootTableConsumable = new("6db9434e-bbe4-4d69-b59b-1644c75ffa46");
        public static readonly Guid NpcAmmoLootTier = new("c0729674-361a-428a-ad9f-3f1a9cd1ec4a");
        public static readonly Guid ConsumableLootTier = new("940393d9-de8c-4cbc-9296-5266dc640971");
        public static readonly Guid FtueInventoryLootTable = new("63e64c81-1aa7-40ae-8f54-368692b3755b");
        public static readonly Guid FtueInventoryLootTableConsumable = new("77554e4a-6bbd-4f45-aa08-235c6a8075c2");
        public static readonly Guid FtueConsumableLootTier = new("273069a1-d560-4b96-81b4-805d0e76f92d");

        // SE2 4.1.1.84 Native Grenades & Throwables
        public static readonly Guid FragGrenadeServer = new("0cfb4e77-fb98-4471-9586-51479ab4c09f");
        public static readonly Guid FragGrenadeToolDef = new("23ffc668-9ecd-4e6a-938e-cc75f6afac3c");
        public static readonly Guid FragGrenadeItemDef = new("f6bdfed0-e151-494a-9153-5061fd934ff8");
        public static readonly Guid FragGrenadeItemServer = new("f71483d1-7d25-4d6f-b623-0cfd9c24e867");
        public static readonly Guid FragGrenadeFuseDef = new("0f9b6ddc-8998-46a5-b9d5-b4896daa6168");
        public static readonly Guid FragGrenadeExplosionDef = new("561b9483-a25b-41a7-9418-71cb73ac4740");
        public static readonly Guid FragGrenadeShrapnelDef = new("e3a74684-a91d-4b0d-b2e5-beb325ff95be");
        public static readonly Guid FragGrenadeShrapnelProjectile = new("65c06a09-8f61-4958-a561-01b430410575");

        public static readonly Guid FlashGrenadeServer = new("1f7dfae7-3173-4a74-a626-a9b77dc00d26");
        public static readonly Guid FlashGrenadeToolDef = new("57c99337-8dfb-45b3-8dc8-d4d9fb2f6d49");
        public static readonly Guid FlashGrenadeItemDef = new("23b6bb19-7891-40ea-8497-f20f06ca6362");
        public static readonly Guid FlashGrenadeItemServer = new("90264a77-f7ae-4f2b-a372-c585da6f2a0b");
        public static readonly Guid FlashGrenadeFuseDef = new("1afa41b6-b51a-44db-a07d-e1673a06076b");
        public static readonly Guid FlashGrenadeExplosionDef = new("94cb2bc0-592f-4af2-9970-81439fc9f024");
        public static readonly Guid FlashGrenadeFlashDef = new("318b89ea-a9c3-4175-ac35-c22253505a8a");

        // SE2 4.1.1.84 Grenade & Flash Behavior Trees
        public static readonly Guid GrenadeReactionSubtreeBt = new("3f10a7ea-e727-4151-909b-3d935791f433");
        public static readonly Guid GrenadeThrowSubtreeBt = new("1b16438e-10e1-47c2-a3a7-061f013be5a8");
        public static readonly Guid GrenadeThrowWardenSubtreeBt = new("6d0c7f0e-4b1a-4e55-9a3e-2f5b8c1d7a90");
        public static readonly Guid GrenadeWatcherSubtreeBt = new("2d08a25c-7d0e-49cf-bd43-8f774f033bb5");
        public static readonly Guid FlashedReactionSubtreeBt = new("2d6a24d5-735b-4cc9-9040-05218f74e144");

        // SE2 4.1.1.84 Jetpack NPC Definitions, Prefabs, Spawn Tables & Systems
        public static readonly Guid JetpackPerceptionProfile = new("7016b591-7df0-42fe-8001-436955c4ec98");
        public static readonly Guid RenegadeJetpackHealthStat = new("404d5cb4-ceb3-4a93-878a-89eaabcfe315");
        public static readonly Guid BoatmanJetpackHealthStat = new("20186f53-072c-42dc-812a-e0f357c841ea");

        public static readonly Guid RenegadeJetpackNpcDef = new("90015ac1-503f-4fe9-9f18-2196d74f3260");
        public static readonly Guid RenegadeFemaleJetpackNpcDef = new("54412a0c-456b-467a-9a17-bbfb3f55be55");
        public static readonly Guid RenegadeJetpackTargeting = new("e2a9d8cc-c092-4ff4-9664-792c09f3ce17");
        public static readonly Guid BoatmanMaleJetpackNpcDef = new("6be821ca-2b77-4225-be36-c9850dc3d7b4");
        public static readonly Guid BoatmanFemaleJetpackNpcDef = new("0a421d44-8b7c-4e76-b33a-59488b431fbf");
        public static readonly Guid BoatmanJetpackTargeting = new("ecb4d3be-0edd-4ad4-b50e-ba245c2e262f");

        public static readonly Guid RenegadeMaleJetpackPrefab = new("d28ca97c-7d0e-4ba0-863c-18dc74ab3e73");
        public static readonly Guid RenegadeFemaleJetpackPrefab = new("0e9088ae-6d6f-4c8b-8ccf-0b4440f92b44");
        public static readonly Guid BoatmanMaleJetpackPrefab = new("080e10f3-3fcb-4574-98f5-644ff98dd8d1");
        public static readonly Guid BoatmanFemaleJetpackPrefab = new("2faaea6c-cf58-458c-a9f8-3d9e41e5da38");

        public static readonly Guid RenegadeJetpackColourVariants = new("4e713100-76ec-48d5-b288-ae2a4e9c5f26");
        public static readonly Guid BoatmanJetpackColourVariants = new("a49d81f4-1f43-4553-adb9-ac21b19c47e2");
        public static readonly Guid BoatmanRenegadeJetpackColourVariants = new("60e74e9c-3a14-4196-b1b5-45d4e7d7701b");

        public static readonly Guid NpcJetpackMovementDef = new("b560bb8b-f7e3-47cd-9925-d6ae46ce18b8");
        public static readonly Guid NpcJetpackBoostMovementDef = new("6d64e67f-91f6-427d-8634-bf142efb3a28");
        public static readonly Guid NpcBackpackMalfunctionDef = new("4536cb4d-4c97-43f4-8a93-8bbf3ed798a2");
        public static readonly Guid JetpackExplosion = new("8e9bf7be-a145-43b2-b006-b437b26c9e6a");
        public static readonly Guid NpcCharacterRagdollImpactDef = new("805efe5c-c7c4-4fd4-8907-88b74c0c6eb4");

        // SE2 4.1.1.84 Jetpack Behavior Trees (13)
        public static readonly Guid JetpackPatrolAndRestBt = new("86318270-8bb3-4edc-b320-a2a3c401437b");
        public static readonly Guid JetpackAlertStateSubtreeBt = new("36dc34bf-b157-40bd-99d1-c5e56700a1d4");
        public static readonly Guid JetpackFireOnTheMoveSubtreeBt = new("936b8800-ac14-48c3-bb68-b57a75c536aa");
        public static readonly Guid JetpackFlightGateWardenSubtreeBt = new("1179c6f4-b9c5-42de-b80f-ea77d3bf0103");
        public static readonly Guid JetpackFlyToCoverSubtreeBt = new("4d719bce-ab7c-4e73-9166-a3b6c37de00d");
        public static readonly Guid JetpackGoToPatrolPointSubtreeBt = new("764bb9da-bf59-4d96-ac54-47f8b855539a");
        public static readonly Guid JetpackHoldVantageSubtreeBt = new("527fe2a6-1f51-49ca-ae75-6d64059942b4");
        public static readonly Guid JetpackLandIfHoveringSubtreeBt = new("e0e55c51-d7b0-4048-9123-7539e96bdeca");
        public static readonly Guid JetpackNoShotWardenSubtreeBt = new("95297274-962b-4185-b825-d6b58599b6ea");
        public static readonly Guid JetpackReloadAndShootSubtreeBt = new("b7d3e5a1-6c2f-4e8b-9a14-3f5d7c9e2b60");
        public static readonly Guid JetpackReturnHomeSubtreeBt = new("126083e8-19a0-47a3-bcc1-4d32d267ba3b");
        public static readonly Guid JetpackSelfPreservationSubtreeBt = new("c607c2e4-561e-4995-ad2c-dd71f56dde5f");
        public static readonly Guid JetpackTakingFireSubtreeBt = new("d98020f1-dd6d-4cfd-b1ff-9c81d47be708");

        // SE2 4.1.1.84 Night Vision, Grid Blocks & Block Schematics
        public static readonly Guid NightVisionDef = new("1c8387f8-5176-45f5-854d-637bbddacc45");
        public static readonly Guid BlockFighterCockpit300 = new("e8be08f9-dd84-48a9-b66f-98691e0c014c");
        public static readonly Guid BlockCockpit150 = new("e3b5f8ef-2446-4504-83ad-8c4091ffdf2f");
        public static readonly Guid BlockMagneticPlate50 = new("54ab72c1-c4b8-4d24-a99f-82f9602c9b5d");
        public static readonly Guid BlockMagneticPlate250 = new("e92be08d-cf0a-481a-b25e-e0cff5b122d3");
        public static readonly Guid BlockLightPanel50 = new("03d1ab8f-4e32-4c1b-a58a-2f6093cbe31d");
        public static readonly Guid BlockLightPanel150 = new("00272e0a-8204-4251-a88c-c7b73c49f788");
        public static readonly Guid BlockLightPanel250 = new("0a66017b-7412-42e3-8d27-6e73d53afe0b");
        public static readonly Guid BlockNeonTubeFlat250 = new("9df5bb3b-f270-4b89-b143-21675994e872");
        public static readonly Guid BlockWindowCurved250 = new("eba11657-04ac-4808-9aba-c3d86cd31ba9");

        public static readonly Guid[] RareBlockSchematicRewards =
        [
            new("40910d9b-9fc2-41ea-9cee-5c7552ca4821"), // RocketLauncherT2Schematic
            new("3f55de23-136a-45d7-9fa5-4e604c11ae3e"), // GatlingT2Schematic
            new("9200fdff-7cca-4d4f-afd7-888577b976dc"), // WarheadT2Schematic
            new("b054cefa-4610-485c-9e59-14dd2d159689"), // FlightSeatSchematic
            new("f48edad8-cbaf-4c1c-93dd-94edb39a01e0"), // AtmoThrustersT3Schematic
            new("4287ecad-dd5d-463f-8d93-6832d4c6aae0"), // MagneticPlateLargeSchematic
            new("e85f4bc8-7dac-43af-90b1-a202b471eb30"), // LightPanelsSchematic
            new("fbff6410-11cf-4c85-8a9f-d93751958518"), // SpaceMovementT2Schematic
            new("89199d71-b879-469e-91eb-b5796b068aa5")  // HybridMovementT2Schematic
        ];
    }

    private static readonly FieldInfo? RagdollPhaseField =
        typeof(CharacterRagdollImpactServerComponent).GetField("_phase", BindingFlags.NonPublic | BindingFlags.Instance);

    public static T? TryGetDef<T>(DefinitionManager? dm, Guid guid) where T : Definition
    {
        if (dm is null) return null;
        try
        {
            return dm.TryGetDefinition<T>(guid, out var def) ? def : null;
        }
        catch
        {
            return null;
        }
    }

    public static T? FindComponentOnEntity<T>(Entity entity) where T : class
    {
        foreach (var comp in Se2WorldContextScanner.EnumerateEntityComponents(entity))
        {
            if (comp is T match)
            {
                return match;
            }
        }

        return null;
    }

    public static List<T> FindAllComponentsOnEntity<T>(Entity entity) where T : class
    {
        var results = new List<T>();
        foreach (var comp in Se2WorldContextScanner.EnumerateEntityComponents(entity))
        {
            if (comp is T match)
            {
                results.Add(match);
            }
        }

        return results;
    }

    public static bool TryAddItemToCompatibleInventory(Entity character, ItemStack stack)
    {
        if (!IsEntityActive(character) || stack.Definition is null || stack.Amount <= FixedPoint.Zero)
        {
            return false;
        }

        foreach (var inv in FindAllComponentsOnEntity<InventoryComponent>(character))
        {
            try
            {
                if (!InventoryComponent.IsItemCompatibleWithInventory(stack.Definition.Type, inv.StaticWhitelistedTypes))
                {
                    continue;
                }

                if (inv.AddItem(stack, allowPartial: true) > FixedPoint.Zero)
                {
                    return true;
                }
            }
            catch
            {
            }
        }

        return false;
    }

    public static bool TryAddItemToCompatibleInventory(Entity character, DefinitionManager dm, Guid itemGuid, int count)
    {
        if (count <= 0) return false;
        if (TryGetDef<ItemDefinition>(dm, itemGuid) is not { } itemDef) return false;
        return TryAddItemToCompatibleInventory(character, new ItemStack(itemDef, FixedPoint.MultiplySafe(FixedPoint.One, count)));
    }

    public static bool TrySetInventoryItemCount(Entity character, DefinitionManager dm, Guid itemGuid, int desiredCount)
    {
        if (!IsEntityActive(character) || dm is null) return false;
        if (TryGetDef<ItemDefinition>(dm, itemGuid) is not { } itemDef) return false;

        var target = Math.Max(0, desiredCount);
        foreach (var inv in FindAllComponentsOnEntity<InventoryComponent>(character))
        {
            try
            {
                if (!InventoryComponent.IsItemCompatibleWithInventory(itemDef.Type, inv.StaticWhitelistedTypes))
                {
                    continue;
                }

                var current = (int)Math.Round((double)inv.CountItem(itemDef));
                if (current == target)
                {
                    return true;
                }

                if (current > target)
                {
                    var delta = FixedPoint.MultiplySafe(FixedPoint.One, current - target);
                    inv.RemoveItemByDef(itemDef, delta);
                    return true;
                }

                var addDelta = FixedPoint.MultiplySafe(FixedPoint.One, target - current);
                return inv.AddItem(new ItemStack(itemDef, addDelta), allowPartial: true) > FixedPoint.Zero;
            }
            catch
            {
            }
        }

        return false;
    }

    /// <summary>
    /// Ensures <paramref name="character"/> carries at least <paramref name="minimumCount"/> of <paramref name="itemGuid"/>
    /// in a compatible inventory without ever removing excess items the player already owns.
    /// </summary>
    public static bool EnsureMinimumInventoryItemCount(Entity? character, DefinitionManager? dm, Guid itemGuid, int minimumCount)
    {
        if (!IsEntityActive(character) || dm is null || minimumCount <= 0) return false;
        if (TryGetDef<ItemDefinition>(dm, itemGuid) is not { } itemDef) return false;

        foreach (var inv in FindAllComponentsOnEntity<InventoryComponent>(character!))
        {
            try
            {
                if (!InventoryComponent.IsItemCompatibleWithInventory(itemDef.Type, inv.StaticWhitelistedTypes))
                {
                    continue;
                }

                var current = (int)Math.Round((double)inv.CountItem(itemDef));
                if (current >= minimumCount)
                {
                    return true;
                }

                var needed = minimumCount - current;
                var added = inv.AddItem(new ItemStack(itemDef, FixedPoint.MultiplySafe(FixedPoint.One, needed)), allowPartial: true);
                var updated = (int)Math.Round((double)inv.CountItem(itemDef));
                return updated >= minimumCount || added > FixedPoint.Zero;
            }
            catch
            {
            }
        }

        return false;
    }

    public static void AppendCrateBonusLootStacks(
        DefinitionManager dm,
        LootDropSettings loot,
        Random rng,
        List<ItemStack> target,
        bool guaranteedSchematic = false)
    {
        if (dm is null || loot is null || target is null) return;

        if (loot.EnableGrenadeLootDrops)
        {
            TryAppendItemStack(dm, target, VanillaGuids.FragGrenadeItemDef, RollCrateBonusCount(loot.FragGrenadeLootMaxStack, rng));
            TryAppendItemStack(dm, target, VanillaGuids.FlashGrenadeItemDef, RollCrateBonusCount(loot.FlashbangLootMaxStack, rng));
        }

        if (loot.EnableBlockSchematicRewards && VanillaGuids.RareBlockSchematicRewards.Length > 0)
        {
            var chance = Math.Clamp(loot.BlockSchematicRewardChancePercent, 0.0, 100.0) / 100.0;
            if (guaranteedSchematic || (chance > 0.0 && rng.NextDouble() < chance))
            {
                var pickGuid = VanillaGuids.RareBlockSchematicRewards[rng.Next(VanillaGuids.RareBlockSchematicRewards.Length)];
                TryAppendItemStack(dm, target, pickGuid, 1);
            }
        }
    }

    public static void SeedCrateBonusRewards(
        Entity containerEntity,
        DefinitionManager dm,
        LootDropSettings loot,
        Random rng,
        bool guaranteedSchematic = false)
    {
        if (!IsEntityActive(containerEntity) || dm is null || loot is null) return;

        var bonusStacks = new List<ItemStack>(3);
        AppendCrateBonusLootStacks(dm, loot, rng, bonusStacks, guaranteedSchematic);
        foreach (var stack in bonusStacks)
        {
            TryAddItemToCompatibleInventory(containerEntity, stack);
        }
    }

    private static int RollCrateBonusCount(int maxStack, Random rng)
    {
        var clampedMax = Math.Clamp(maxStack, 0, 10);
        return clampedMax > 0 ? rng.Next(1, clampedMax + 1) : 0;
    }

    private static void TryAppendItemStack(DefinitionManager dm, List<ItemStack> target, Guid itemGuid, int count)
    {
        if (count <= 0) return;
        if (TryGetDef<ItemDefinition>(dm, itemGuid) is { } itemDef)
        {
            target.Add(new ItemStack(itemDef, FixedPoint.MultiplySafe(FixedPoint.One, count)));
        }
    }

    public static bool IsBoatmanNpc(DefinitionManager? dm, Entity npcEntity)
    {
        if (!IsEntityActive(npcEntity)) return false;
        var npcComp = FindComponentOnEntity<NPCComponent>(npcEntity);
        if (npcComp?.Definition is not { } def) return false;

        var guid = def.Guid;
        if (guid == VanillaGuids.BoatmanNpcDef ||
            guid == VanillaGuids.BoatmanMaleJetpackNpcDef ||
            guid == VanillaGuids.BoatmanFemaleJetpackNpcDef)
        {
            return true;
        }

        if (dm is not null)
        {
            var boatmanTargeting = TryGetDef<AITargetingDefinition>(dm, VanillaGuids.BoatmanTargeting);
            var boatmanJetpackTargeting = TryGetDef<AITargetingDefinition>(dm, VanillaGuids.BoatmanJetpackTargeting);
            if ((boatmanTargeting is not null && ReferenceEquals(def.Targeting, boatmanTargeting)) ||
                (boatmanJetpackTargeting is not null && ReferenceEquals(def.Targeting, boatmanJetpackTargeting)))
            {
                return true;
            }
        }

        var str = def.DebugName ?? string.Empty;
        return str.Contains("Boatman", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsJetpackNpc(DefinitionManager? dm, Entity npcEntity)
    {
        if (!IsEntityActive(npcEntity)) return false;
        if (FindComponentOnEntity<BackpackMalfunctionComponent>(npcEntity) is not null)
        {
            return true;
        }

        var npcComp = FindComponentOnEntity<NPCComponent>(npcEntity);
        if (npcComp?.Definition is not { } def) return false;

        var guid = def.Guid;
        if (guid == VanillaGuids.RenegadeJetpackNpcDef ||
            guid == VanillaGuids.RenegadeFemaleJetpackNpcDef ||
            guid == VanillaGuids.BoatmanMaleJetpackNpcDef ||
            guid == VanillaGuids.BoatmanFemaleJetpackNpcDef)
        {
            return true;
        }

        if (dm is not null)
        {
            var jetpackPerc = TryGetDef<PerceptionProfileDefinition>(dm, VanillaGuids.JetpackPerceptionProfile);
            if (jetpackPerc is not null && ReferenceEquals(def.Perception, jetpackPerc))
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryReadBackpackMalfunctionState(
        Entity? npcEntity,
        out BackpackMalfunctionComponent? component,
        out float damage,
        out BackpackMalfunctionPhase phase)
    {
        component = null;
        damage = 0f;
        phase = BackpackMalfunctionPhase.None;
        if (!IsEntityActive(npcEntity))
        {
            return false;
        }

        component = FindComponentOnEntity<BackpackMalfunctionComponent>(npcEntity!);
        if (component is null)
        {
            return false;
        }

        try
        {
            phase = component.Phase;
            damage = component.Damage;
            return true;
        }
        catch
        {
            // BackpackMalfunctionComponent.Damage / Phase access Entity.Data.Get<...>(), which throws
            // "Data not found" if the ECS data struct is not yet initialized or was already detached.
            component = null;
            damage = 0f;
            phase = BackpackMalfunctionPhase.None;
            return false;
        }
    }

    public static bool IsNpcRagdolledOrMalfunctioning(Entity npcEntity)
    {
        if (!IsEntityActive(npcEntity)) return false;

        if (TryReadBackpackMalfunctionState(npcEntity, out _, out _, out var malfPhase) &&
            malfPhase != BackpackMalfunctionPhase.None)
        {
            return true;
        }

        var ragdoll = FindComponentOnEntity<CharacterRagdollImpactServerComponent>(npcEntity);
        if (ragdoll is not null && RagdollPhaseField?.GetValue(ragdoll) is Enum phaseEnum)
        {
            if (Convert.ToInt32(phaseEnum) != 0)
            {
                return true;
            }
        }

        return false;
    }

    public static Entity? FindServerPlayerCharacter(Keen.VRage.Core.Game.Systems.Session? serverSession, Vector3D? clientPlayerPosition)
    {
        if (serverSession is null) return null;
        var identities = Se2WorldContextScanner.TryFindComponent<IdentitiesSessionComponent>(serverSession);
        Entity? best = null;
        var bestDistSq = double.MaxValue;
        Entity? nearestAny = null;
        var nearestAnyDistSq = double.MaxValue;

        foreach (var entity in Se2WorldContextScanner.SafeEnumerateEntities(serverSession.Entities))
        {
            if (!IsEntityInServerScene(serverSession, entity)) continue;

            var hasLife = false;
            var hasAi = false;
            SeatableComponent? seatable = null;
            foreach (var comp in Se2WorldContextScanner.EnumerateEntityComponents(entity))
            {
                if (comp is CharacterLifeComponent) hasLife = true;
                else if (comp is Keen.Game2.Simulation.GameSystems.AI.AIControllerComponent) hasAi = true;
                else if (comp is SeatableComponent sc) seatable = sc;
            }

            if (!hasLife || hasAi) continue;
            if (identities is not null && identities.IsHostileNPC(entity)) continue;

            if (!clientPlayerPosition.HasValue)
            {
                return entity;
            }

            Vector3D? effectivePos = null;
            if (seatable?.CurrentSeat?.Entity is { } seatEntity &&
                (Se2WorldContextScanner.TryReadWorldTransform(seatEntity, out var seatWt) ||
                 (Se2WorldContextScanner.TryResolveOwningCubeGrid(seatEntity)?.Entity is { } gridEntity &&
                  Se2WorldContextScanner.TryReadWorldTransform(gridEntity, out seatWt))))
            {
                effectivePos = seatWt.Position;
            }
            else if (Se2WorldContextScanner.TryReadWorldTransform(entity, out var wt))
            {
                effectivePos = wt.Position;
            }

            if (!effectivePos.HasValue)
            {
                nearestAny ??= entity;
                continue;
            }

            var dSq = (effectivePos.Value - clientPlayerPosition.Value).LengthSquared();
            if (dSq < nearestAnyDistSq)
            {
                nearestAnyDistSq = dSq;
                nearestAny = entity;
            }

            if (dSq < bestDistSq && dSq < 64.0)
            {
                bestDistSq = dSq;
                best = entity;
            }
        }

        return best ?? nearestAny;
    }

    /// <summary>
    /// Enqueues <paramref name="serverWork"/> onto Space Engineers 2's In-Process Server Thread via
    /// <see cref="TimerSessionComponent.InvokeOnce"/> (<c>TimeSource.GameTime</c>) so server-only DCS mutations,
    /// <c>ReplicationCommandBuffer</c> broadcasts, and <c>NetworkStory</c> continuations never race simulation jobs
    /// from <c>VRageCore.UpdateQueue</c> (Main/Client Thread).
    /// </summary>
    public static bool InvokeOnServerSimulationThread(
        Keen.VRage.Core.Game.Systems.Session? serverSession,
        Action serverWork)
    {
        ArgumentNullException.ThrowIfNull(serverWork);
        if (serverSession is null || serverSession.IsUnloading)
        {
            return false;
        }

        var serverTimer = Se2WorldContextScanner.TryFindComponent<TimerSessionComponent>(serverSession);
        if (serverTimer is not null)
        {
            serverTimer.InvokeOnce(
                TimeSpan.Zero,
                () =>
                {
                    if (serverSession.IsUnloading) return;
                    serverWork();
                },
                Keen.VRage.Core.Game.GameSystems.GameTimes.TimeSource.GameTime);
            return true;
        }

        serverWork();
        return true;
    }

    public static bool IsEntityInServerScene(
        Keen.VRage.Core.Game.Systems.Session? serverSession,
        Entity? entity)
    {
        if (serverSession is null || serverSession.IsUnloading || !IsEntityActive(entity))
        {
            return false;
        }

        try
        {
            return serverSession.IsEntityInScene(entity!);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Verifies that <paramref name="seat"/> is a genuine server-simulation <see cref="SeatComponent"/> (never a
    /// client-only <c>ModelChangingSeatComponent</c> whose sibling <c>CockpitControllableComponent</c> calls
    /// <c>Entity.Get("Controllable")</c>) and that both the seat block and its parent grid belong to <paramref name="serverSession"/>.
    /// </summary>
    public static bool IsServerSimulationSeat(
        Keen.VRage.Core.Game.Systems.Session? serverSession,
        SeatComponent? seat)
    {
        return seat is not null &&
               seat.GetType() == typeof(SeatComponent) &&
               IsEntityInServerScene(serverSession, seat.Entity) &&
               IsEntityInServerScene(serverSession, seat.Parent);
    }

    /// <summary>
    /// Boards <paramref name="passenger"/> into <paramref name="seat"/> strictly on the In-Process Server Thread.
    /// Enforces that both <paramref name="seat"/> and <paramref name="passenger"/> belong to <paramref name="serverSession"/>'s
    /// DCS scene (rejecting client <c>ModelChangingSeatComponent</c> instances that trigger <c>KeyNotFoundException: Controllable</c>),
    /// guards <see cref="SeatableComponent.CurrentSeat"/> assertions, and pauses <see cref="BehaviorTreeComponent"/> while seated.
    /// </summary>
    public static bool TryBoardSeatOnServerThread(
        Keen.VRage.Core.Game.Systems.Session? serverSession,
        SeatComponent? seat,
        Entity? passenger,
        Action<bool>? onCompletedOnServerThread = null)
    {
        if (!IsServerSimulationSeat(serverSession, seat) ||
            !IsEntityInServerScene(serverSession, passenger) ||
            IsNpcRagdolledOrMalfunctioning(passenger!) ||
            FindComponentOnEntity<SeatableComponent>(passenger!) is not { CurrentSeat: null })
        {
            return false;
        }

        var capturedServer = serverSession!;
        var capturedSeat = seat!;
        var capturedPassenger = passenger!;
        return InvokeOnServerSimulationThread(
            capturedServer,
            () =>
            {
                var boarded = false;
                BehaviorTreeComponent? btComp = null;
                var wasBtPaused = false;
                try
                {
                    if (!capturedServer.IsUnloading &&
                        IsServerSimulationSeat(capturedServer, capturedSeat) &&
                        IsEntityInServerScene(capturedServer, capturedPassenger) &&
                        !IsNpcRagdolledOrMalfunctioning(capturedPassenger) &&
                        FindComponentOnEntity<SeatableComponent>(capturedPassenger) is { CurrentSeat: null } &&
                        !capturedSeat.HasPilot &&
                        capturedSeat.Pilot is null &&
                        capturedSeat.IsFunctional &&
                        capturedSeat.CanSeat(capturedPassenger))
                    {
                        if (FindComponentOnEntity<AIMovementComponent>(capturedPassenger) is { } aiMove)
                        {
                            aiMove.ClearFacingOverride();
                            aiMove.ClearPatrol();
                            aiMove.Stop();
                        }

                        btComp = FindComponentOnEntity<BehaviorTreeComponent>(capturedPassenger);
                        if (btComp is not null)
                        {
                            wasBtPaused = btComp.IsPaused;
                            SetBehaviorTreePaused(btComp, true);
                        }

                        _ = capturedSeat.TrySetPilotAsync(capturedPassenger);
                        boarded = capturedSeat.HasPilot && ReferenceEquals(capturedSeat.Pilot, capturedPassenger);
                        if (!boarded && btComp is not null)
                        {
                            SetBehaviorTreePaused(btComp, wasBtPaused);
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (!boarded && btComp is not null)
                    {
                        SetBehaviorTreePaused(btComp, wasBtPaused);
                    }

                    BridgeDiagnosticsLogger.Warn("SeatBoarding", "Server-thread TrySetPilotAsync failed.", ex);
                }
                finally
                {
                    try
                    {
                        onCompletedOnServerThread?.Invoke(boarded);
                    }
                    catch
                    {
                    }
                }
            });
    }

    /// <summary>
    /// Dismounts <paramref name="expectedPassenger"/> from <paramref name="seat"/> strictly on the In-Process Server Thread,
    /// guarding Keen's <c>Pilot != null</c>, <c>seat.Parent != null</c>, and <c>CurrentSeat == seat</c> assertions across
    /// <see cref="SeatComponent"/> and <see cref="SeatableComponent"/>, and resuming <see cref="BehaviorTreeComponent"/>.
    /// </summary>
    public static bool TryUnboardSeatOnServerThread(
        Keen.VRage.Core.Game.Systems.Session? serverSession,
        SeatComponent? seat,
        Entity? expectedPassenger,
        Action? onCompletedOnServerThread = null)
    {
        if (serverSession is null || serverSession.IsUnloading || seat is null)
        {
            if (IsEntityInServerScene(serverSession, expectedPassenger) &&
                FindComponentOnEntity<BehaviorTreeComponent>(expectedPassenger!) is { IsPaused: true } btFallback)
            {
                SetBehaviorTreePaused(btFallback, false);
            }

            try { onCompletedOnServerThread?.Invoke(); } catch { }
            return false;
        }

        var capturedServer = serverSession;
        var capturedSeat = seat;
        return InvokeOnServerSimulationThread(
            capturedServer,
            () =>
            {
                var pilotToResume = expectedPassenger ?? capturedSeat.Pilot;
                try
                {
                    if (!capturedServer.IsUnloading &&
                        IsServerSimulationSeat(capturedServer, capturedSeat) &&
                        capturedSeat.HasPilot &&
                        capturedSeat.Pilot is not null &&
                        (expectedPassenger is null || ReferenceEquals(capturedSeat.Pilot, expectedPassenger)) &&
                        FindComponentOnEntity<SeatableComponent>(capturedSeat.Pilot) is { } seatable &&
                        ReferenceEquals(seatable.CurrentSeat, capturedSeat))
                    {
                        pilotToResume = capturedSeat.Pilot;
                        _ = capturedSeat.TryClearPilotAsync();
                    }
                }
                catch (Exception ex)
                {
                    BridgeDiagnosticsLogger.Warn("SeatBoarding", "Server-thread TryClearPilotAsync failed.", ex);
                }
                finally
                {
                    if (IsEntityInServerScene(capturedServer, pilotToResume) &&
                        FindComponentOnEntity<BehaviorTreeComponent>(pilotToResume!) is { IsPaused: true } btComp)
                    {
                        SetBehaviorTreePaused(btComp, false);
                    }

                    try
                    {
                        onCompletedOnServerThread?.Invoke();
                    }
                    catch
                    {
                    }
                }
            });
    }

    public static void SetBehaviorTreePaused(BehaviorTreeComponent? btComp, bool paused)
    {
        if (btComp is null || btComp.IsPaused == paused)
        {
            return;
        }

        try
        {
            BridgeReflectionHelpers.SetMemberValue(btComp, nameof(BehaviorTreeComponent.IsPaused), paused);
        }
        catch
        {
        }
    }

    public static bool IsEntityActive(Entity? entity) =>
        entity is { Scene: not null } && !entity.DEntity.IsEmpty;

    /// <summary>
    /// Safely closes a server entity using Keen's required <c>moveToStaging: true</c> lifecycle.
    /// Passing <c>moveToStaging: false</c> skips immediate <c>RemoveEntityFromScene</c>, leaving corpses/objects inside
    /// <c>TrashRemovalJobSystem</c> while queued in <c>PendingEntitiesForClose</c>, which triggers a fatal double-close
    /// <see cref="NullReferenceException"/> inside <c>Session.AreParentsPendingForClose -&gt; HierarchyComponent.get_Parent()</c>.
    /// </summary>
    public static bool SafeCloseServerEntity(
        Keen.VRage.Core.Game.Systems.Session? serverSession,
        Entity? entity,
        NPCSpawnerSessionComponent? spawner = null)
    {
        if (serverSession is null || serverSession.IsUnloading || !IsEntityActive(entity))
        {
            return false;
        }

        try
        {
            if (!serverSession.IsEntityInScene(entity!))
            {
                return false;
            }

            if (FindComponentOnEntity<NPCComponent>(entity!) is not null)
            {
                var resolvedSpawner = spawner ?? Se2WorldContextScanner.TryFindComponent<NPCSpawnerSessionComponent>(serverSession);
                if (resolvedSpawner is not null)
                {
                    var handle = new NPCSpawnerSessionComponent.SpawnedNPC(entity!);
                    resolvedSpawner.DespawnNPC(in handle);
                    return true;
                }
            }

            serverSession.MarkEntityForClose(entity!, moveToStaging: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsHostileNpc(Entity entity, IdentitiesSessionComponent? identities)
    {
        try
        {
            return identities is not null && identities.IsHostileNPC(entity);
        }
        catch
        {
            return false;
        }
    }

    public static IdentityId ResolveNpcIdentity(IdentitiesSessionComponent? identities, bool hostile)
    {
        if (identities is null) return default;

        var member = hostile ? "HostileNPCIdentity" : "NPCIdentity";
        if (BridgeReflectionHelpers.GetMemberValue(identities, member) is IdentityId id)
        {
            return id;
        }

        return default;
    }

    public static IReadOnlyList<CharacterLifeComponent> EnumerateHostileLivingNpcs(
        Keen.VRage.Core.Game.Systems.Session? serverSession,
        IdentitiesSessionComponent? identities)
    {
        if (serverSession is null || identities is null) return [];
        var list = new List<CharacterLifeComponent>();
        foreach (var life in Se2WorldContextScanner.FindAllComponents<CharacterLifeComponent>(serverSession))
        {
            if (!life.IsAlive) continue;
            var entity = life.Entity;
            if (!IsEntityActive(entity)) continue;
            if (IsHostileNpc(entity!, identities))
            {
                list.Add(life);
            }
        }

        return list;
    }

    public static Vector3D ResolveLocalUp(Se2WorldContextScanner.PlayerContextInfo player)
    {
        if (player.CharacterEntity is not null && Se2WorldContextScanner.TryReadWorldTransform(player.CharacterEntity, out var bodyWt))
        {
            var up3 = Vector3.Transform(Vector3.Up, bodyWt.Orientation);
            var upD = new Vector3D(up3.X, up3.Y, up3.Z);
            if (upD.Normalize() > 1e-4)
            {
                return upD;
            }
        }

        return new Vector3D(0, 1, 0);
    }

    public static (Vector3D Forward, Vector3D Right) BuildTangentFrame(Vector3D localUp, Vector3D? preferredForward = null)
    {
        var up = localUp;
        if (up.Normalize() < 1e-4)
        {
            up = new Vector3D(0, 1, 0);
        }

        var fwd = preferredForward ?? new Vector3D(0, 0, -1);
        var tangent = fwd - up * Vector3D.Dot(fwd, up);
        if (tangent.Normalize() < 1e-4)
        {
            var fallback = Math.Abs(Vector3D.Dot(up, new Vector3D(0, 0, -1))) > 0.9
                ? new Vector3D(1, 0, 0)
                : new Vector3D(0, 0, -1);
            tangent = fallback - up * Vector3D.Dot(fallback, up);
            if (tangent.Normalize() < 1e-4)
            {
                tangent = new Vector3D(1, 0, 0);
            }
        }

        var right = Vector3D.Cross(tangent, up);
        if (right.Normalize() < 1e-4)
        {
            right = new Vector3D(1, 0, 0);
        }

        return (tangent, right);
    }

    public static bool TryGetGravityAtPoint(
        Session? serverSession,
        Vector3D worldPosition,
        Entity? probeEntity,
        out Vector3 gravityMps2)
    {
        gravityMps2 = Vector3.Zero;
        if (serverSession is null || serverSession.IsUnloading)
        {
            return false;
        }

        try
        {
            var gravitySession = Se2WorldContextScanner.TryFindComponent<GravitySessionComponent>(serverSession);
            if (gravitySession is not null)
            {
                var probe = IsEntityInServerScene(serverSession, probeEntity)
                    ? probeEntity!.DEntity
                    : (FindServerPlayerCharacter(serverSession, worldPosition)?.DEntity ?? default);
                gravityMps2 = gravitySession.GetGravityAtPoint(probe, worldPosition).GravitySum;
                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="worldPosition"/> is in zero or micro-gravity
    /// (<c>|g| &lt; 0.5 m/s^2</c>, accounting for both planetary gravity wells and ship/station artificial gravity generators).
    /// </summary>
    public static bool IsZeroOrMicroGravity(
        Session? serverSession,
        Vector3D worldPosition,
        Entity? probeEntity = null)
    {
        if (TryGetGravityAtPoint(serverSession, worldPosition, probeEntity, out var gravityMps2))
        {
            return gravityMps2.LengthSquared() < 0.25f;
        }

        return !TryFindNearestPlanet(serverSession, worldPosition, out _, out _);
    }

    public static Vector3D ResolveLocalUpAtPosition(
        Session? serverSession,
        Vector3D worldPosition,
        Se2WorldContextScanner.PlayerContextInfo player)
    {
        if (serverSession is not null)
        {
            try
            {
                var gravitySession = Se2WorldContextScanner.TryFindComponent<GravitySessionComponent>(serverSession);
                if (gravitySession is not null)
                {
                    // Pass a server-session DEntity (or default), never client player.CharacterEntity.DEntity,
                    // and isolate this probe so a failure never skips TryResolvePlanetaryRadialUp.
                    var serverChar = FindServerPlayerCharacter(serverSession, worldPosition);
                    var probe = serverChar?.DEntity ?? default;
                    var gravity = gravitySession.GetGravityAtPoint(probe, worldPosition).GravitySum;
                    var gravVec = new Vector3D(-gravity.X, -gravity.Y, -gravity.Z);
                    if (gravVec.Normalize() > 1e-4)
                    {
                        return gravVec;
                    }
                }
            }
            catch
            {
            }

            if (TryResolvePlanetaryRadialUp(serverSession, worldPosition, out var radialUp))
            {
                return radialUp;
            }
        }

        return ResolveLocalUp(player);
    }

    public static bool TryResolvePlanetaryRadialUp(
        Session? serverSession,
        Vector3D worldPosition,
        out Vector3D radialUp)
    {
        radialUp = new Vector3D(0, 1, 0);
        try
        {
            if (TryFindNearestPlanet(serverSession, worldPosition, out _, out var planetWt))
            {
                var vec = worldPosition - planetWt.Position;
                if (vec.Normalize() > 1e-4)
                {
                    radialUp = vec;
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    public static bool TryFindNearestPlanet(
        Session? serverSession,
        Vector3D worldPosition,
        out VoxelPlanetComponent? planet,
        out WorldTransform planetTransform)
    {
        planet = null;
        planetTransform = WorldTransform.Identity;
        if (serverSession is null) return false;

        var bestDist = double.PositiveInfinity;
        foreach (var candidate in Se2WorldContextScanner.FindAllComponents<VoxelPlanetComponent>(serverSession))
        {
            if (candidate.Entity is null || !Se2WorldContextScanner.TryReadWorldTransform(candidate.Entity, out var wt))
            {
                continue;
            }

            var maxInfluence = Math.Max(candidate.AtmosphereRadius, candidate.RadiusWithMaxHills) + 500.0;
            var dist = DistanceBetween(worldPosition, wt.Position);
            if (dist <= maxInfluence && dist < bestDist)
            {
                bestDist = dist;
                planet = candidate;
                planetTransform = wt;
            }
        }

        return planet is not null;
    }

    public static bool TrySnapToPlanetSurface(
        Session? serverSession,
        Vector3D candidateWorldPos,
        Vector3D referenceAnchorPos,
        Vector3D localUp,
        double maxVerticalDeltaMeters,
        out Vector3D snappedWorldPos)
    {
        snappedWorldPos = candidateWorldPos;
        if (!TryFindNearestPlanet(serverSession, candidateWorldPos, out var planet, out var planetWt) || planet is null)
        {
            return false;
        }

        try
        {
            var invQ = Quaternion.Conjugate(planetWt.Orientation);
            var localCandidate = Se2WorldContextScanner.RotateVectorByQuaternion(candidateWorldPos - planetWt.Position, invQ);
            if (!planet.QuerySurfacePosition(
                    new Vector3((float)localCandidate.X, (float)localCandidate.Y, (float)localCandidate.Z),
                    out Vector3 surfaceLocal,
                    lod: 0,
                    pinned: false))
            {
                return false;
            }

            var surfaceWorld = planetWt.Position + Se2WorldContextScanner.RotateVectorByQuaternion(
                new Vector3D(surfaceLocal.X, surfaceLocal.Y, surfaceLocal.Z),
                planetWt.Orientation);

            var verticalDelta = Math.Abs(Vector3D.Dot(surfaceWorld - referenceAnchorPos, localUp));
            if (verticalDelta > maxVerticalDeltaMeters)
            {
                return false;
            }

            snappedWorldPos = surfaceWorld;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static WorldTransform CreateOrientedTransform(Vector3D spawnPosition, Vector3D faceTargetPosition, Vector3D localUp)
    {
        var up = localUp;
        if (up.Normalize() < 1e-4)
        {
            up = new Vector3D(0, 1, 0);
        }

        var toTarget = faceTargetPosition - spawnPosition;
        var forward = toTarget - up * Vector3D.Dot(toTarget, up);
        if (forward.Normalize() < 1e-4)
        {
            (forward, _) = BuildTangentFrame(up);
        }

        var orient = Quaternion.CreateFromForwardUp(
            new Vector3((float)forward.X, (float)forward.Y, (float)forward.Z),
            new Vector3((float)up.X, (float)up.Y, (float)up.Z));
        return new WorldTransform(spawnPosition, orient);
    }

    public static bool TryRaycastPhysics(
        Session? serverSession,
        Vector3D fromPos,
        Vector3D toPos,
        out Vector3D hitPosition,
        out Vector3 hitNormal)
    {
        hitPosition = toPos;
        hitNormal = Vector3.Up;
        if (serverSession is null || serverSession.IsUnloading)
        {
            return false;
        }

        if (DistanceBetween(fromPos, toPos) < 0.05)
        {
            return false;
        }

        try
        {
            var physics = Se2WorldContextScanner.TryFindComponent<IPhysics>(serverSession);
            if (physics is null)
            {
                return false;
            }

            using var hits = new Buffer<SweepQueryHit>(4, Allocator.Pool, "SE2CD_SpawnRay");
            var args = RayCastArgs.CreateFromTo(fromPos, toPos);
            try
            {
                physics.CastRay(hits.GetReference(), in args, CollisionPreset.Closest);
                if (hits.Count > 0)
                {
                    var hit = hits[0];
                    hitPosition = hit.Position;
                    hitNormal = hit.Normal;
                    return true;
                }

                return false;
            }
            finally
            {
                args.Dispose();
            }
        }
        catch
        {
            return false;
        }
    }

    public static bool HasOverheadCover(
        Session? serverSession,
        Vector3D worldPosition,
        Vector3D localUp,
        double maxCeilingMeters = 24.0)
    {
        var start = worldPosition + localUp * 1.6;
        var end = worldPosition + localUp * Math.Max(4.0, maxCeilingMeters);
        return TryRaycastPhysics(serverSession, start, end, out _, out _);
    }

    public static WorldTransform ComputeSurfaceAlignedTransform(
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        Vector3D anchorPos,
        Vector3D faceTargetPos,
        double offsetX,
        double offsetZ,
        double heightAboveSurface,
        Vector3D? preferredForward = null)
    {
        var anchorUp = ResolveLocalUpAtPosition(serverSession, anchorPos, player);
        var (tangentFwd, tangentRight) = BuildTangentFrame(anchorUp, preferredForward ?? player.CameraForward);
        var candidatePos = anchorPos + tangentFwd * offsetX + tangentRight * offsetZ;
        var isSheltered = HasOverheadCover(serverSession, anchorPos, anchorUp);

        // Cave / indoor wall clearance: ONLY pull spawns inward when actually under overhead cover (cave/building/overhang),
        // so outdoor hillside slopes never falsely pull open-world spawns right next to the player.
        if (isSheltered)
        {
            var rayOrigin = anchorPos + anchorUp * 1.4;
            var rayTarget = candidatePos + anchorUp * 1.4;
            if (TryRaycastPhysics(serverSession, rayOrigin, rayTarget, out var wallHit, out _))
            {
                var hitDist = DistanceBetween(rayOrigin, wallHit);
                if (hitDist >= 6.5)
                {
                    var dir = wallHit - rayOrigin;
                    if (dir.Normalize() > 1e-4)
                    {
                        candidatePos = rayOrigin + dir * Math.Max(4.0, hitDist - 2.5) - anchorUp * 1.4;
                    }
                }
                else
                {
                    var fwdDist = Math.Clamp(Math.Sqrt(offsetX * offsetX + offsetZ * offsetZ), 12.0, 26.0);
                    var lateral = Math.Clamp(offsetZ * 0.35, -8.0, 8.0);
                    var altCandidate = anchorPos + tangentFwd * fwdDist + tangentRight * lateral;
                    var altTarget = altCandidate + anchorUp * 1.4;
                    if (TryRaycastPhysics(serverSession, rayOrigin, altTarget, out var altWallHit, out _))
                    {
                        var altDist = DistanceBetween(rayOrigin, altWallHit);
                        var altDir = altWallHit - rayOrigin;
                        if (altDist >= 5.0 && altDir.Normalize() > 1e-4)
                        {
                            candidatePos = rayOrigin + altDir * Math.Max(3.5, altDist - 2.2) - anchorUp * 1.4;
                        }
                        else
                        {
                            candidatePos = anchorPos + tangentFwd * 6.0;
                        }
                    }
                    else
                    {
                        candidatePos = altCandidate;
                    }
                }
            }
        }

        var localUp = ResolveLocalUpAtPosition(serverSession, candidatePos, player);

        // Indoors/caves: snap to the local cave floor/deck via short downward physics ray (never up onto a mountain roof).
        // Outdoors: snap to the planet surface at the full requested horizontal distance.
        Vector3D groundPos;
        if (isSheltered)
        {
            groundPos = TryRaycastPhysics(
                serverSession,
                candidatePos + localUp * 5.0,
                candidatePos - localUp * 16.0,
                out var floorHit,
                out _)
                ? floorHit
                : candidatePos;
        }
        else if (TrySnapToPlanetSurface(
            serverSession,
            candidatePos,
            anchorPos,
            localUp,
            maxVerticalDeltaMeters: 60.0,
            out var snapped))
        {
            groundPos = snapped;
        }
        else if (TryRaycastPhysics(
            serverSession,
            candidatePos + localUp * 12.0,
            candidatePos - localUp * 24.0,
            out var outdoorFloorHit,
            out _))
        {
            groundPos = outdoorFloorHit;
        }
        else
        {
            groundPos = candidatePos;
        }

        return CreateOrientedTransform(groundPos + localUp * heightAboveSurface, faceTargetPos, localUp);
    }

    public static WorldTransform ComputeRelativeTransform(
        Se2WorldContextScanner.PlayerContextInfo player,
        double forwardDistance,
        double rightOffset,
        double heightOffset)
    {
        var basePos = player.PlayerPosition ?? Vector3D.Zero;
        var orient = Quaternion.Identity;
        if (player.CharacterEntity is not null && Se2WorldContextScanner.TryReadWorldTransform(player.CharacterEntity, out var bodyWt))
        {
            orient = bodyWt.Orientation;
        }

        var localUp = ResolveLocalUp(player);
        var fallback = Vector3.Transform(Vector3.Forward, orient);
        var (tangent, right) = BuildTangentFrame(
            localUp,
            player.CameraForward ?? new Vector3D(fallback.X, fallback.Y, fallback.Z));

        var pos = basePos + tangent * forwardDistance + right * rightOffset + localUp * heightOffset;
        return new WorldTransform(pos, orient);
    }

    public static (Se2WorldContextScanner.WorldGridInfo? BaseGrid, string? BaseName, Se2WorldContextScanner.WorldGridInfo? NearestGrid) ResolveBaseGridD9(
        Session? serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        double baseDetectionRadiusMeters)
    {
        if (serverSession is null || !player.PlayerPosition.HasValue)
        {
            return (null, null, null);
        }

        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);
        var grids = Se2WorldContextScanner.CollectWorldGridCandidates(
            coreScene,
            serverSession,
            player.PlayerPosition,
            ownership,
            player.LocalOwnerId);
        if (grids.Count == 0)
        {
            return (null, null, null);
        }

        var radius = Math.Max(50.0, baseDetectionRadiusMeters);
        Se2WorldContextScanner.WorldGridInfo? ownedStatic = null;
        Se2WorldContextScanner.WorldGridInfo? fallbackStatic = null;
        Se2WorldContextScanner.WorldGridInfo? nearestWithinRadius = null;

        foreach (var g in grids)
        {
            var dist = g.DistanceMeters ?? double.PositiveInfinity;
            if (dist > radius) continue;

            nearestWithinRadius ??= g;
            if (ownedStatic is null && g.IsStatic && g.IsOwnedByLocalPlayer)
            {
                ownedStatic = g;
            }

            if (fallbackStatic is null && g.IsStatic && g.BlockCount >= BridgeProtocolConstants.MinBaseFallbackBlockCount)
            {
                fallbackStatic = g;
            }
        }

        var d9Base = ownedStatic ?? fallbackStatic;
        var nearest = d9Base ?? nearestWithinRadius ?? grids[0];
        return (d9Base, d9Base?.DisplayName, nearest);
    }

    public static Vector3D GetGridWorldCenter(Se2WorldContextScanner.WorldGridInfo grid)
    {
        var localCenter = (grid.LocalAabbMin + grid.LocalAabbMax) * 0.5;
        return grid.WorldPosition + Se2WorldContextScanner.RotateVectorByQuaternion(localCenter, grid.Orientation);
    }

    public static (Vector3D AnchorPosition, string Label) ResolveTacticalTargetAnchor(
        Session serverSession,
        Se2WorldContextScanner.PlayerContextInfo player,
        CombatDirectorProfile profile,
        WaveTargetMode? waveTarget,
        ParatrooperDropTarget? dropTarget,
        Se2WorldContextScanner.WorldGridInfo? cachedBaseGrid,
        Random? rng = null)
    {
        var playerPos = player.PlayerPosition!.Value;
        var baseRadius = Math.Max(50.0, profile.Safety.BaseDetectionRadiusMeters);
        var extendedRadius = baseRadius * 1.5;
        var coreScene = Se2WorldContextScanner.TryResolveGameCoreScene();
        var ownership = Se2WorldContextScanner.TryFindComponent<OwnershipSessionComponent>(serverSession);

        (Vector3D, string)? TryResolveAntenna()
        {
            var antennas = Se2WorldContextScanner.CollectPlayerAntennas(serverSession, playerPos, ownership, player.LocalOwnerId);
            foreach (var ant in antennas)
            {
                if (ant.DistanceMeters <= extendedRadius)
                {
                    return (ant.WorldPosition, ant.DisplayName);
                }
            }

            return null;
        }

        (Vector3D, string)? TryResolveOwnedBuilding(bool allowD9Fallback)
        {
            if (allowD9Fallback && cachedBaseGrid is { } cached)
            {
                var label = string.IsNullOrWhiteSpace(cached.DisplayName) ? "Base" : cached.DisplayName!;
                return (GetGridWorldCenter(cached), label);
            }

            var grids = Se2WorldContextScanner.CollectWorldGridCandidates(coreScene, serverSession, playerPos, ownership, player.LocalOwnerId);
            foreach (var g in grids)
            {
                if (g.IsStatic && g.IsOwnedByLocalPlayer && (g.DistanceMeters ?? double.PositiveInfinity) <= extendedRadius)
                {
                    var label = string.IsNullOrWhiteSpace(g.DisplayName) ? "Player Building" : g.DisplayName!;
                    return (GetGridWorldCenter(g), label);
                }
            }

            if (allowD9Fallback)
            {
                var (d9Base, _, _) = ResolveBaseGridD9(serverSession, player, baseRadius);
                if (d9Base is { } fallbackBase)
                {
                    var label = string.IsNullOrWhiteSpace(fallbackBase.DisplayName) ? "Base" : fallbackBase.DisplayName!;
                    return (GetGridWorldCenter(fallbackBase), label);
                }
            }

            return null;
        }

        (Vector3D, string)? TryResolveOwnedVehicle()
        {
            var grids = Se2WorldContextScanner.CollectWorldGridCandidates(coreScene, serverSession, playerPos, ownership, player.LocalOwnerId);
            foreach (var g in grids)
            {
                if (!g.IsStatic && g.IsOwnedByLocalPlayer && (g.DistanceMeters ?? double.PositiveInfinity) <= extendedRadius)
                {
                    var label = string.IsNullOrWhiteSpace(g.DisplayName) ? "Player Vehicle" : g.DisplayName!;
                    return (GetGridWorldCenter(g), label);
                }
            }

            return null;
        }

        if (waveTarget.HasValue)
        {
            switch (waveTarget.Value)
            {
                case WaveTargetMode.Antenna:
                    if (TryResolveAntenna() is { } ant) return ant;
                    break;
                case WaveTargetMode.PlayerVehicle:
                    if (TryResolveOwnedVehicle() is { } veh) return veh;
                    break;
                case WaveTargetMode.Base:
                    if (TryResolveOwnedBuilding(allowD9Fallback: true) is { } bld) return bld;
                    break;
                case WaveTargetMode.Nearest:
                {
                    var baseGrid = cachedBaseGrid;
                    if (baseGrid is null)
                    {
                        (baseGrid, _, _) = ResolveBaseGridD9(serverSession, player, baseRadius);
                    }

                    if (baseGrid is { } nearestBase &&
                        (nearestBase.DistanceMeters ?? double.PositiveInfinity) <= Math.Max(60.0, baseRadius * 0.5))
                    {
                        var label = string.IsNullOrWhiteSpace(nearestBase.DisplayName) ? "NearestBase" : nearestBase.DisplayName!;
                        return (GetGridWorldCenter(nearestBase), label);
                    }

                    break;
                }
                case WaveTargetMode.PriorityAuto:
                {
                    var priorities = profile.Npc.TargetPriorities;
                    if (priorities.TargetPlayerAntennas && TryResolveAntenna() is { } pAnt) return pAnt;
                    if (priorities.AttackPlayerVehicles && TryResolveOwnedVehicle() is { } pVeh) return pVeh;
                    if (priorities.AttackPlayerBuildings && TryResolveOwnedBuilding(allowD9Fallback: false) is { } pBld) return pBld;
                    if (TryResolveOwnedBuilding(allowD9Fallback: true) is { } fallbackBld) return fallbackBld;
                    break;
                }
            }

            return (playerPos, "Player");
        }

        if (dropTarget.HasValue)
        {
            switch (dropTarget.Value)
            {
                case ParatrooperDropTarget.Antenna:
                    if (TryResolveAntenna() is { } ant) return ant;
                    break;
                case ParatrooperDropTarget.PlayerVehicle:
                    if (TryResolveOwnedVehicle() is { } veh) return veh;
                    break;
                case ParatrooperDropTarget.Base:
                    if (TryResolveOwnedBuilding(allowD9Fallback: true) is { } bld) return bld;
                    break;
                case ParatrooperDropTarget.Random:
                {
                    var random = rng ?? Random.Shared;
                    if (TryResolveOwnedBuilding(allowD9Fallback: true) is { } randBase && random.NextDouble() < 0.5)
                    {
                        return randBase;
                    }

                    var angle = random.NextDouble() * (2.0 * Math.PI);
                    var dist = 35.0 + (random.NextDouble() * 65.0);
                    var up = ResolveLocalUp(player);
                    var (fwd, right) = BuildTangentFrame(up, player.CameraForward);
                    var shifted = playerPos + (fwd * (Math.Cos(angle) * dist)) + (right * (Math.Sin(angle) * dist));
                    return (shifted, "RandomSector");
                }
            }
        }

        return (playerPos, "Player");
    }

    private static readonly FieldInfo? PerceptionElapsedTimeField =
        typeof(PerceptionSessionComponent).GetField("_elapsedGameTime", BindingFlags.NonPublic | BindingFlags.Instance);

    public static double GetPerceptionElapsedTime(PerceptionSessionComponent? perception)
    {
        try
        {
            if (perception is not null && PerceptionElapsedTimeField?.GetValue(perception) is double gt)
            {
                return gt;
            }
        }
        catch
        {
        }

        return 0.0;
    }

    public static void TryWriteInitialThreat(
        Entity npcEntity,
        Session? serverSession,
        Vector3D threatPosition,
        double durationSeconds = 90.0)
    {
        if (!IsEntityActive(npcEntity)) return;

        try
        {
            var perception = serverSession is not null
                ? Se2WorldContextScanner.TryFindComponent<PerceptionSessionComponent>(serverSession)
                : null;
            var elapsed = GetPerceptionElapsedTime(perception);

            var percState = perception?.GetPerceptionState(npcEntity);
            if (percState is not null)
            {
                percState.RestoreAlertness(AlertnessState.Alert, 1.0f);
                percState.HasAudioThreat = true;
                percState.AudioThreatPosition = threatPosition;
                percState.AudioAlertBoost = Math.Max(percState.AudioAlertBoost, 1.0f);
                percState.AudioThreatExpireTime = elapsed + durationSeconds;
                percState.AlertnessDecayDelayMultiplier = Math.Max(percState.AlertnessDecayDelayMultiplier, 4.0f);
            }

            var btComp = FindComponentOnEntity<BehaviorTreeComponent>(npcEntity);
            var bb = btComp?.EntityBlackboard;
            if (bb is not null)
            {
                bb.Set(PerceptionBlackboardKeys.AlertnessState, (int)AlertnessState.Alert);
                bb.Set(PerceptionBlackboardKeys.AlertnessLevel, 1.0f);
                bb.Set(PerceptionBlackboardKeys.HasThreat, true);
                bb.Set(PerceptionBlackboardKeys.ThreatPosition, threatPosition);
            }
        }
        catch
        {
        }
    }

    public static int? TryReadInt(JsonElement? args, string key)
    {
        if (args.HasValue && args.Value.ValueKind == JsonValueKind.Object &&
            args.Value.TryGetProperty(key, out var prop) && prop.TryGetInt32(out var val))
        {
            return val;
        }

        return null;
    }

    public static double? TryReadDouble(JsonElement? args, string key)
    {
        if (args.HasValue && args.Value.ValueKind == JsonValueKind.Object &&
            args.Value.TryGetProperty(key, out var prop) && prop.TryGetDouble(out var val) && double.IsFinite(val))
        {
            return val;
        }

        return null;
    }

    public static bool? TryReadBool(JsonElement? args, string key)
    {
        if (args.HasValue && args.Value.ValueKind == JsonValueKind.Object &&
            args.Value.TryGetProperty(key, out var prop))
        {
            if (prop.ValueKind == JsonValueKind.True) return true;
            if (prop.ValueKind == JsonValueKind.False) return false;
        }

        return null;
    }

    public static string? TryReadString(JsonElement? args, string key)
    {
        if (args.HasValue && args.Value.ValueKind == JsonValueKind.Object &&
            args.Value.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            var s = prop.GetString();
            return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        }

        return null;
    }

    public static TEnum? TryReadEnum<TEnum>(JsonElement? args, string key) where TEnum : struct, Enum
    {
        var raw = TryReadString(args, key);
        if (raw is not null && Enum.TryParse<TEnum>(raw, ignoreCase: true, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static readonly FieldInfo? AiMovementControllerField =
        typeof(AIMovementComponent).GetField("_controller", BindingFlags.NonPublic | BindingFlags.Instance);

    public static bool TryMoveNpcTo(
        AIMovementComponent? aiMove,
        Vector3D destination,
        bool useStopDistance,
        bool allowPartialPath,
        MoveSpeed speed,
        float customSpeed,
        float arriveDistance)
    {
        if (aiMove is null || !IsEntityActive(aiMove.Entity))
        {
            return false;
        }

        try
        {
            if (AiMovementControllerField is not null && AiMovementControllerField.GetValue(aiMove) is null)
            {
                return false;
            }

            aiMove.MoveTo(destination, useStopDistance, allowPartialPath, speed, customSpeed, arriveDistance);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static readonly FieldInfo? PendingTreeBlackboardField =
        typeof(BehaviorTreeComponent).GetField(
            "PendingTreeBlackboard",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

    private static readonly FieldInfo? PendingEntityBlackboardField =
        typeof(BehaviorTreeComponent).GetField(
            "PendingEntityBlackboard",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

    /// <summary>
    /// Marks <c>ftue_bark_played</c> on an NPC's <see cref="BehaviorTreeComponent"/> blackboards and stops any active
    /// <c>FTUENPC_Bark.def</c> line on <see cref="NPCDialogComponent"/>. In SE2 4.1.1.32+, Keen repurposed
    /// <c>StandardFight.def</c> for the first FTUE Renegade with a 16-second male grinder tutorial monologue
    /// (<c>event:/Dialog/NPCBarks/FTUENPCBark</c>) gated by <c>BlackboardCheckNode("ftue_bark_played", NotExists)</c>.
    /// </summary>
    public static void SuppressFtueBarkOnNpc(Entity? npcCharacter)
    {
        if (npcCharacter is null || !IsEntityActive(npcCharacter))
        {
            return;
        }

        try
        {
            var btComp = FindComponentOnEntity<BehaviorTreeComponent>(npcCharacter);
            if (btComp is not null)
            {
                var strId = StringId.Get("ftue_bark_played");
                var key = new BlackboardKey(strId);
                btComp.TreeBlackboard?.Set(key, string.Empty);
                btComp.EntityBlackboard?.Set(key, string.Empty);

                if (PendingTreeBlackboardField?.GetValue(btComp) is IDictionary<StringId, object> pendingTree)
                {
                    pendingTree[strId] = string.Empty;
                }

                if (PendingEntityBlackboardField?.GetValue(btComp) is IDictionary<StringId, object> pendingEntity)
                {
                    pendingEntity[strId] = string.Empty;
                }
            }

            var dialogComp = FindComponentOnEntity<NPCDialogComponent>(npcCharacter);
            if (dialogComp is { IsBarking: true, CurrentBark: { } activeBark } &&
                activeBark.Guid == VanillaGuids.FtueNpcBarkDialog)
            {
                dialogComp.StopBark();
            }
        }
        catch
        {
        }
    }

    public static double DistanceBetween(Vector3D a, Vector3D b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        var dz = a.Z - b.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    public static bool HasNativeKeenGrenades(DefinitionManager? dm)
    {
        if (dm is null) return false;
        try
        {
            if (TryGetDef<PrefabDefinition>(dm, VanillaGuids.FragGrenadeItemServer) is not null ||
                TryGetDef<PrefabDefinition>(dm, VanillaGuids.FlashGrenadeItemServer) is not null)
            {
                return true;
            }

            foreach (var def in dm.GetDefinitionsOfTypeAndDescendants<Definition>())
            {
                if (def is null) continue;
                var typeName = def.GetType().Name;
                if (typeName.Contains("Grenade", StringComparison.OrdinalIgnoreCase) ||
                    typeName.Contains("Throwable", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }
}
