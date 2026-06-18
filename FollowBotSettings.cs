using GameHelper.Plugin;

namespace FollowBot
{
    public sealed class FollowBotSettings : IPSettings
    {
        public int MaxActionsPerSecond = 5; 
        public bool IsEnabled = true;
        public int ToggleKey = 113; 
        public string TargetPlayerName = "Default Leader";
        public string KeyToPress = "T";
        public int StopDistance = 15;
        public int PathGridSize = 5;
        public bool EnableScatter = true;
        public int ScatterTriggerDistance = 10;
        public int ScatterMoveDistance = 15;
        public bool HumanizedClicks = true;
        public int RandomDelayMin = 100;
        public int RandomDelayMax = 500;

        // NEW LOOTING SETTINGS
        public bool EnableLooting = false;
public int LootRadius = 800;
public int LootHoverDelay = 150;
public int MaxLootRetries = 3; // New: Number of attempts per item

public int LootTimeoutSeconds = 4;
public int LootGridRadius = 15; // NEW: The approach distance before clicking
    }
}