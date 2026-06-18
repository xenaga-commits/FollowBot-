using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using ImGuiNET;
using GameHelper;
using GameHelper.Plugin;
using GameHelper.RemoteEnums;
using GameHelper.RemoteEnums.Entity;
using GameHelper.RemoteObjects.Components;
using GameHelper.RemoteObjects.States.InGameStateObjects;
using GameHelper.Utils;
using GameOffsets.Natives;
using GameOffsets.Objects.UiElement;
using ProcessMemoryUtilities.Managed; 
using ProcessMemoryUtilities.Native;
using Newtonsoft.Json; 
using FollowBot.Pathing; 

namespace FollowBot
{
    public sealed class FollowBot : PCore<FollowBotSettings>
    {
        // ===== Coordinate Conversion Constant =====
        private const float GridToWorldMultiplier = 10.87f;
        private Looter _looter = new Looter();
        
        // ===== Windows API Imports =====
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int X, int Y);
        [DllImport("user32.dll")] private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint cButtons, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr hObject);

        private const uint MOUSEEVENTF_LEFTDOWN = 0x02;
        private const uint MOUSEEVENTF_LEFTUP = 0x04;
        private const uint KEYEVENTF_KEYDOWN = 0x0000;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const byte VK_RETURN = 0x0D; 

        // ===== Internal State =====
        private bool wasToggleKeyPressed = false;
        private bool isMovementKeyPressed = false;
        private DateTime? leaderMissingSince = null; 
        private DateTime lastRefreshResetTime = DateTime.Now; 
        private int hardRefreshAttempts = 0;
        
        // GLOBAL RATE LIMITER STATE
        private DateTime _lastGlobalActionTime = DateTime.MinValue;

        // Hover/Click Logic
        private DateTime hoverStartTime = DateTime.MinValue;
        private bool isHovering = false;
        private uint targetPortalId = 0;

        // Anti-Loop Logic
        private int portalsUsedWithoutSeeingLeader = 0;
        private const int MAX_PORTAL_ATTEMPTS = 2; 
        private DateTime lastPortalEntryTime = DateTime.MinValue;
        private int clicksOnSamePortal = 0;
        private HashSet<uint> ignoredPortalIds = new HashSet<uint>();

        // ===== UI Logic Vars =====
        private static IntPtr ProcessHandle = IntPtr.Zero;
        private static int _handlePid = 0;
        private DateTime lastPartyClickTime = DateTime.MinValue; 
        private int partyClickAttempts = 0; 
        private const int MAX_PARTY_CLICK_ATTEMPTS = 3; 
        
        // Dialog Logic Vars
        private Random _rng = new Random();
        private double _currentDialogDelay = 2000; 
        private DateTime _lastDialogActionTime = DateTime.MinValue;

        // Dynamic State Polling
        private bool _cachedPartyActive = false;
        private DateTime _lastPartyStateCheck = DateTime.MinValue;
        private double _partyStateCheckInterval = 1.0; 

        // Window Scaling Cache
        private System.Drawing.Rectangle lastWindowRect = System.Drawing.Rectangle.Empty;
        private float globalScaleX = 1.0f;
        private float globalScaleY = 1.0f;
        
        // Click Sequence State
        private bool isPerformingClickSequence = false;
        private DateTime sequenceStartTime = DateTime.MinValue;
        private bool _isPortalSequence = false; 
        private int _clickStage = 0; 

        // ===== DEATH LOGIC VARS =====
        private bool isDead = false;
        private DateTime deathTime = DateTime.MinValue;
        private bool hasClickedResurrect = false;
        private DateTime lastDeathCheckTime = DateTime.MinValue;

        // ===== PATHFINDING VARS =====
        private PathFinder? _pathFinder;
        private string _lastAreaId = string.Empty;

        // ===== HUMANIZED MOVEMENT VARS =====
        private DateTime _nextMovementClickTime = DateTime.MinValue;
        private DateTime _nextScatterClickTime = DateTime.MinValue;

        // ===== TRANSITION INTERACTION VARS =====
        private DateTime _lastTransitionClickTime = DateTime.MinValue;
        private int _transitionClickStage = 0; 
        private DateTime _transitionStageStartTime = DateTime.MinValue;
        
        // ===== VAAL RUINS VARS =====
        private int _vaalTransitionStage = 0;
        private DateTime _vaalTransitionTimer = DateTime.MinValue;
        
        // ===== HIDEOUT PORTAL RETRY VARS =====
        private int _hideoutPortalStage = 0;
        private DateTime _hideoutPortalTimer = DateTime.MinValue;
        
        // DEBUG VARS
        private string _debugVaalStatus = "Inactive";
        private string _debugLeaderStatus = "Unknown";
        private string _debugTargetStatus = "None";

        // ===== Hotkey Definition for UI =====
        private readonly string[] _keyNames = { "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12", "Insert", "Delete", "Home", "End" };
        private readonly int[] _keyValues =   { 112,  113,  114,  115,  116,  117,  118,  119,  120,  121,   122,   123,   45,       46,       36,     35    };

        // ===== Configuration Paths =====
        private string ConfigDir => Path.Combine(this.DllDirectory, "config");
        private string ConfigPath => Path.Combine(ConfigDir, "followbot_settings.json");

        // ===== Settings UI =====
        public override void DrawSettings()
        {
            // --- LOOTING SETTINGS ---
            ImGui.TextColored(new Vector4(0, 1, 0, 1), "--- LOOTING ---");
            ImGui.Checkbox("Enable Auto-Looting", ref Settings.EnableLooting);
            if (Settings.EnableLooting)
            {
                ImGui.SliderInt("Loot Radius", ref Settings.LootRadius, 100, 2000);
                ImGui.SliderInt("Loot Approach Grid Radius", ref Settings.LootGridRadius, 2, 50);
                ImGui.SliderInt("Loot Delay (ms)", ref Settings.LootHoverDelay, 50, 500);
                ImGui.SliderInt("Max Retries", ref Settings.MaxLootRetries, 1, 10);
                ImGui.SliderInt("Roam Timeout (s)", ref Settings.LootTimeoutSeconds, 1, 10);
            }
            ImGui.Separator();
            ImGui.Text("=== FOLLOW BOT SETTINGS ===");
            
            // 1. GLOBAL LIMITER AT TOP
            ImGui.TextColored(new Vector4(0, 1, 1, 1), "Global Safety Limit");
            ImGui.SliderInt("Max Actions Per Sec", ref Settings.MaxActionsPerSecond, 1, 20);
            ImGui.Separator();

            // 2. ENABLE & HOTKEY
            ImGui.Checkbox("Enable Follow Bot", ref Settings.IsEnabled);
            
            int currentKeyIndex = Array.IndexOf(_keyValues, Settings.ToggleKey);
            if (currentKeyIndex == -1) currentKeyIndex = 1; 
            if (ImGui.Combo("Toggle Hotkey", ref currentKeyIndex, _keyNames, _keyNames.Length))
            {
                Settings.ToggleKey = _keyValues[currentKeyIndex];
            }

            ImGui.Separator();
            ImGui.InputText("Leader Player Name", ref Settings.TargetPlayerName, 256);
            ImGui.InputText("Movement Key", ref Settings.KeyToPress, 2);
            ImGui.Separator();

            // --- VAAL RUINS DEBUGGER ---
            ImGui.TextColored(new Vector4(1, 0.5f, 0, 1), "=== VAAL RUINS DEBUGGER ===");
            ImGui.Text($"Current Area ID: {Core.States.InGameStateObject.CurrentWorldInstance.AreaDetails.Id}");
            ImGui.Text($"Current Area Name: {Core.States.InGameStateObject.CurrentWorldInstance.AreaDetails.Name}");
            ImGui.Text($"Logic Status: {_debugVaalStatus}");
            ImGui.Text($"Leader Found: {_debugLeaderStatus}");
            ImGui.Text($"Action: {_debugTargetStatus}");
            ImGui.Separator();
            
            ImGui.Text("Movement Logic");
            ImGui.SliderInt("Stop Distance", ref Settings.StopDistance, 5, 100);
            ImGui.SliderInt("Path Grid Size", ref Settings.PathGridSize, 4, 24);
            
            // 3. SCATTER SETTINGS
            ImGui.Checkbox("Enable Anti-Stacking (Tight Spaces)", ref Settings.EnableScatter);
            if (Settings.EnableScatter)
            {
                ImGui.Indent();
                ImGui.SliderInt("Trigger Distance", ref Settings.ScatterTriggerDistance, 5, 50);
                ImGui.SliderInt("Move Away Dist", ref Settings.ScatterMoveDistance, 10, 100);
                ImGui.Unindent();
            }
            ImGui.Separator();

            // --- Humanization Settings ---
            ImGui.Text("Humanization & Delays");
            ImGui.Checkbox("Humanized Interactions", ref Settings.HumanizedClicks);
            
            ImGui.SliderInt("Min Click Delay (ms)", ref Settings.RandomDelayMin, 0, 1000);
            ImGui.SliderInt("Max Click Delay (ms)", ref Settings.RandomDelayMax, 0, 1000);
            if (Settings.RandomDelayMax < Settings.RandomDelayMin) Settings.RandomDelayMax = Settings.RandomDelayMin;

            ImGui.Separator();
            if (ImGui.Button("Save Settings Now"))
            {
                SaveSettings();
            }

            if (isDead)
                ImGui.TextColored(new Vector4(1, 0, 0, 1), "STATUS: DEAD - Attempting Recovery...");
            else
                ImGui.Text($"Status: Alive. Area: {_lastAreaId}");
        }

        public override void OnEnable(bool isGameOpened) 
        {
            try
            {
                Directory.CreateDirectory(ConfigDir);
                if (File.Exists(ConfigPath))
                {
                    var json = File.ReadAllText(ConfigPath);
                    var loaded = JsonConvert.DeserializeObject<FollowBotSettings>(json);
                    if (loaded != null) this.Settings = loaded;
                }
            }
            catch (Exception e) { Console.WriteLine($"[FollowBot] Load Error: {e.Message}"); }
        }

        public override void OnDisable() 
        {
            ReleaseMovementKey();
            CloseAndResetHandle();
        }
        
        public override void SaveSettings()
        {
            try 
            {
                Directory.CreateDirectory(ConfigDir);
                var jsonString = JsonConvert.SerializeObject(this.Settings, Formatting.Indented);
                File.WriteAllText(ConfigPath, jsonString);
            }
            catch (Exception e) { Console.WriteLine($"[FollowBot] Save Error: {e.Message}"); }
        }

        // ===== Helper: Global Rate Check =====
        private bool CanPerformGlobalAction()
        {
            double minDelayMs = 1000.0 / Math.Max(1, Settings.MaxActionsPerSecond);
            if ((DateTime.Now - _lastGlobalActionTime).TotalMilliseconds < minDelayMs) return false;
            return true;
        }

        private void RegisterGlobalAction()
        {
            _lastGlobalActionTime = DateTime.Now;
        }

        // ===== Main Loop =====
        public override void DrawUI()
        {
            UpdateGlobalScale();
            HandleToggleKey();

            if (!Settings.IsEnabled || Core.States.GameCurrentState != GameStateTypes.InGameState || !Core.Process.Foreground)
            {
                ReleaseMovementKey();
                ResetClickState();
                isPerformingClickSequence = false; 
                _transitionClickStage = 0;
                _vaalTransitionStage = 0;
                _debugVaalStatus = "Bot Disabled/Bg";
                return;
            }

            UpdatePathfinder(); 
            CheckDeathState();

            if (isDead)
            {
                ExecuteDeathLogic();
                return; 
            }

            if (Settings.IsEnabled)
            {
                RunPartyScanner();
            }

            ExecuteFollowLogic();
        }

        private void UpdatePathfinder()
        {
            var area = Core.States.InGameStateObject.CurrentAreaInstance;
            var world = Core.States.InGameStateObject.CurrentWorldInstance;
            if (area == null || world == null) return;

            string areaId = world.AreaDetails.Id;
            if (areaId != _lastAreaId)
            {
                try 
                {
                    _pathFinder = new PathFinder(area, Math.Max(4, Settings.PathGridSize));
                    _lastAreaId = areaId;
                }
                catch { }
            }
        }

        private void RunPartyScanner()
        {
            if (isPerformingClickSequence)
            {
                HandleClickSequence();
                return;
            }
            if ((DateTime.Now - lastPortalEntryTime).TotalSeconds < 5.0) return;

            // Global Limit Check for Scanner Start
            if (!CanPerformGlobalAction()) return;

            bool inHideout = false;
            if (Core.States.InGameStateObject.CurrentWorldInstance.Address != IntPtr.Zero)
                inHideout = Core.States.InGameStateObject.CurrentWorldInstance.AreaDetails.IsHideout;

            var currentArea = Core.States.InGameStateObject.CurrentAreaInstance;
            var player = currentArea.Player;

            if (inHideout)
            {
                if (FindPortal(currentArea, player) != null) return; 
            }

            var gameUiAddr = Core.States.InGameStateObject.GameUi.Address;
            if (gameUiAddr == IntPtr.Zero) return;
            var rootUi = Read<UiElement>(gameUiAddr);
            
            UiElement targetParent = default;
            bool foundParent = false;

            if (rootUi.Length == 116) { targetParent = rootUi; foundParent = true; }
            else {
                for (int i = 0; i < rootUi.Length; i++) {
                    var child = rootUi.GetChild(i);
                    if (child.Length == 116) { targetParent = child; foundParent = true; break; }
                }
            }

            if (!foundParent) return;

            UiElement partyList = default;
            if (targetParent.Length > 15) {
                var child15 = targetParent.GetChild(15);
                if (child15.Length > 0) partyList = child15.GetChild(0);
            }

            if ((DateTime.Now - _lastPartyStateCheck).TotalSeconds > _partyStateCheckInterval)
            {
                if (partyList.Address != IntPtr.Zero && partyList.Length > 0) {
                    _cachedPartyActive = true; _partyStateCheckInterval = 15.0;
                } else {
                    _cachedPartyActive = false; _partyStateCheckInterval = 5.0;
                }
                _lastPartyStateCheck = DateTime.Now;
            }

            if (_cachedPartyActive)
            {
                if (FindLeaderByName(currentArea) != null) { partyClickAttempts = 0; return; }
                if (partyClickAttempts >= MAX_PARTY_CLICK_ATTEMPTS) return;
                if ((DateTime.Now - lastPartyClickTime).TotalSeconds < 3.0) return;

                if (partyList.Address != IntPtr.Zero && partyList.Length > 0)
                {
                    var memberRow = partyList.GetChild(0); 
                    if (memberRow.Length >= 5)
                    {
                        var btnElement = memberRow.GetChild(4);
                        if (btnElement.IsVisible)
                        {
                            StartClickSequence(btnElement, false);
                            partyClickAttempts++;
                            lastPartyClickTime = DateTime.Now;
                        }
                    }
                }
            }
            else
            {
                if ((DateTime.Now - _lastDialogActionTime).TotalMilliseconds < _currentDialogDelay) return;
                if (targetParent.Length > 111)
                {
                    var child111 = targetParent.GetChild(111);
                    if (child111.Length > 1)
                    {
                        var dialogBox = child111.GetChild(1);
                        if (dialogBox.IsVisible)
                        {
                            StartClickSequence(dialogBox, true);
                            _currentDialogDelay = _rng.Next(2000, 5000);
                            _lastDialogActionTime = DateTime.Now;
                        }
                    }
                }
            }
        }

        private void StartClickSequence(UiElement target, bool clickBottomLeft)
        {
            // Initial check: Can we start?
            if (!CanPerformGlobalAction()) return;

            var rect = GetScreenRect(target);
            var center = (rect.Min + rect.Max) / 2;
            var gameWindow = lastWindowRect;
            float targetX, targetY;

            if (clickBottomLeft)
            {
                targetX = rect.Min.X + 15.0f;
                targetY = rect.Max.Y - 15.0f;
                _isPortalSequence = false;
            }
            else
            {
                targetX = center.X;
                targetY = center.Y;
                _isPortalSequence = true;
            }

            if (targetX > 0 && targetY > 0 && targetX < gameWindow.Width && targetY < gameWindow.Height)
            {
                SetCursorPos(gameWindow.X + (int)targetX, gameWindow.Y + (int)targetY);
                isPerformingClickSequence = true;
                sequenceStartTime = DateTime.Now;
                _clickStage = 0; 
                ReleaseMovementKey();
            }
        }

        private void HandleClickSequence()
        {
            // Rate limit check inside sequence
            if (!CanPerformGlobalAction()) return;

            double elapsed = (DateTime.Now - sequenceStartTime).TotalMilliseconds;

            if (!_isPortalSequence)
            {
                if (elapsed > 500) 
                {
                    mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
                    RegisterGlobalAction(); // COUNT ACTION
                    isPerformingClickSequence = false;
                }
                return;
            }

            if (_clickStage == 0)
            {
                if (elapsed > 500)
                {
                    mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
                    RegisterGlobalAction(); // COUNT ACTION
                    _clickStage = 1;
                    sequenceStartTime = DateTime.Now; 
                }
            }
            else if (_clickStage == 1)
            {
                if (elapsed > 200)
                {
                    // PRESS ENTER #1
                    keybd_event(VK_RETURN, 0, KEYEVENTF_KEYDOWN, UIntPtr.Zero);
                    keybd_event(VK_RETURN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                    RegisterGlobalAction(); // COUNT ACTION
                    
                    // STOP HERE (Removed Stage 2)
                    isPerformingClickSequence = false;
                    lastPartyClickTime = DateTime.Now;
                    lastPortalEntryTime = DateTime.Now; 
                }
            }
        }

        // =========================================================
        //               FOLLOW LOGIC & PATH CLEAR CHECK
        // =========================================================
        public bool IsPathClear(Vector2 targetGridPos)
        {
            var area = Core.States.InGameStateObject.CurrentAreaInstance;
            if (area == null || !area.Player.TryGetComponent<Render>(out var myRender)) return false;

            if (_pathFinder != null)
            {
                var startNode = _pathFinder.PoeToGrid(new Vector2(myRender.GridPosition.X, myRender.GridPosition.Y));
                var endNode = _pathFinder.PoeToGrid(targetGridPos);
                var path = _pathFinder.FindPathAStar(startNode, endNode, out _, out _);
                
                if (path == null || path.Count == 0) return false;
                
                // STRICT WALL CHECK: Must reach exactly the item's node (margin 1.5 grid units)
                var lastNode = path.Last();
                if (Vector2.Distance(lastNode, endNode) > 1.5f) return false; 
                
                return true;
            }
            return false; // MUST BE FALSE: If pathfinder isn't loaded, assume wall is in the way
        }

        private void ExecuteFollowLogic()
        {
            if (isPerformingClickSequence) return;

            var currentArea = Core.States.InGameStateObject.CurrentAreaInstance;
            var player = currentArea.Player;
            if (!player.TryGetComponent<Render>(out var pRenderComp)) return;

            // DRAW CIRCLE VISUALIZATION
            if (Settings.EnableLooting)
            {
                DrawCircleOnGround(pRenderComp, Settings.LootRadius, new Vector4(0, 1, 0, 1));
            }

            string areaId = Core.States.InGameStateObject.CurrentWorldInstance.AreaDetails.Id;
            string areaName = Core.States.InGameStateObject.CurrentWorldInstance.AreaDetails.Name;

            bool isVaalRuins = (!string.IsNullOrEmpty(areaId) && areaId.Equals("IncursionHub", StringComparison.OrdinalIgnoreCase)) ||
                               (!string.IsNullOrEmpty(areaName) && areaName.Equals("Vaal Ruins", StringComparison.OrdinalIgnoreCase));

            if (isVaalRuins)
            {
                _debugVaalStatus = "Active (Zone Detected)";
                HandleVaalRuins(currentArea, player);
                return;
            }
            else
            {
                _debugVaalStatus = "Inactive";
                _vaalTransitionStage = 0; 
            }

            bool inHideout = false;
            bool inTown = false;
            if (Core.States.InGameStateObject.CurrentWorldInstance.Address != IntPtr.Zero)
            {
                inHideout = Core.States.InGameStateObject.CurrentWorldInstance.AreaDetails.IsHideout;
                inTown = Core.States.InGameStateObject.CurrentWorldInstance.AreaDetails.IsTown;
            }

            if (portalsUsedWithoutSeeingLeader >= MAX_PORTAL_ATTEMPTS && inHideout)
            {
                ReleaseMovementKey();
                ResetClickState();
                return; 
            }

            var leader = FindLeaderByName(currentArea);

            if ((DateTime.Now - lastRefreshResetTime).TotalSeconds > 10)
            {
                hardRefreshAttempts = 0;
                clicksOnSamePortal = 0;
                ignoredPortalIds.Clear();
                lastRefreshResetTime = DateTime.Now;
            }

            // --- LEADER FOUND ---
            if (leader != null && leader.TryGetComponent<Render>(out var lRender))
            {
                Vector2 leaderGrid = new Vector2(lRender.GridPosition.X, lRender.GridPosition.Y);
                Vector2 botGrid = new Vector2(pRenderComp.GridPosition.X, pRenderComp.GridPosition.Y);
                
                float distToLeader = Vector2.Distance(botGrid, leaderGrid);
                float gridLootRadius = Settings.LootRadius / GridToWorldMultiplier; // Convert World Radius to Grid Radius

                // 1. Leader Distance Override Check
                if (distToLeader > gridLootRadius)
                {
                    if (_looter.Stage != 0) 
                    {
                        _looter.Reset();
                        _nextMovementClickTime = DateTime.MinValue; // FORCE IMMEDIATE OVERRIDE CLICK TO LEADER
                    }
                }
                // 2. Looter Check (Passing Leader's position and the CORRECTED radius)
                else if (_looter.Run(this, botGrid, leaderGrid, gridLootRadius))
                {
                    // Looter handles its own movement/clicks now
                    return; 
                }

                leaderMissingSince = null;
                ResetClickState();
                portalsUsedWithoutSeeingLeader = 0;
                partyClickAttempts = 0;
                
                if (inTown)
                {
                    ReleaseMovementKey();
                }
                else if (inHideout)
                {
                    var mapDevice = FindMapDevice(currentArea);
                    if (mapDevice != null && mapDevice.TryGetComponent<Render>(out var mdRender))
                    {
                        var mdPos = new Vector2(mdRender.GridPosition.X, mdRender.GridPosition.Y);
                        
                        if (Vector2.Distance(botGrid, mdPos) > 150)
                        {
                            if (CanPerformGlobalAction()) 
                            {
                                MoveTowardGrid(mdPos, mdRender.WorldPosition.Z);
                                PressAndHoldMovementKey();
                                RegisterGlobalAction();
                            }
                        }
                        else
                        {
                            ReleaseMovementKey();
                        }
                    }
                    else
                    {
                        ReleaseMovementKey();
                    }
                }
                else
                {
                    // --- IN MAP / COMBAT ---
                    if (Settings.EnableScatter && distToLeader < Settings.ScatterTriggerDistance)
                    {
                        if (DateTime.Now >= _nextScatterClickTime && CanPerformGlobalAction())
                        {
                            double angle = _rng.NextDouble() * Math.PI * 2;
                            float scatterDist = Settings.ScatterMoveDistance + _rng.Next(0, 5); 
                            
                            float dx = (float)Math.Cos(angle) * scatterDist;
                            float dy = (float)Math.Sin(angle) * scatterDist;
                            
                            Vector2 scatterTarget = new Vector2(botGrid.X + dx, botGrid.Y + dy);
                            
                            MoveTowardGrid(scatterTarget, pRenderComp.WorldPosition.Z);
                            PerformMoveClick(); 
                            
                            _nextScatterClickTime = DateTime.Now.AddMilliseconds(_rng.Next(Settings.RandomDelayMin, Settings.RandomDelayMax));
                        }
                        return;
                    }

                    if (distToLeader > Settings.StopDistance) 
                    { 
                        if (DateTime.Now >= _nextMovementClickTime && CanPerformGlobalAction())
                        {
                            bool pathExists = MoveTowardGrid(leaderGrid, lRender.WorldPosition.Z);
                            
                            if (!pathExists)
                            {
                                var transition = FindAreaTransition(currentArea, player);
                                if (transition != null && transition.TryGetComponent<Render>(out var tRender))
                                {
                                    ReleaseMovementKey();
                                    HandleTransitionInteraction(transition, tRender);
                                    return;
                                }
                            }
                            
                            PerformMoveClick(); 
                            _nextMovementClickTime = DateTime.Now.AddMilliseconds(_rng.Next(Settings.RandomDelayMin, Settings.RandomDelayMax));
                        }
                    }
                    else 
                    { 
                        ReleaseMovementKey(); 
                    }
                }
            }
            // --- LEADER MISSING ---
            else
            {
                ReleaseMovementKey();
                if ((DateTime.Now - lastPortalEntryTime).TotalSeconds < 5.0) return; 
                
                if (portalsUsedWithoutSeeingLeader >= MAX_PORTAL_ATTEMPTS && inHideout) { ResetClickState(); return; }

                if (leaderMissingSince == null) leaderMissingSince = DateTime.Now;
                double missingMs = (DateTime.Now - leaderMissingSince.Value).TotalMilliseconds;
                
                if (missingMs > 500 && hardRefreshAttempts < 3)
                {
                    IntPtr currentAddress = currentArea.Address;
                    if (currentAddress != IntPtr.Zero) 
                    { 
                        Core.States.InGameStateObject.CurrentAreaInstance.Address = IntPtr.Zero; 
                        Core.States.InGameStateObject.CurrentAreaInstance.Address = currentAddress; 
                        hardRefreshAttempts++; 
                    }
                }

                if (!CanPerformGlobalAction()) return;

                var portal = FindPortal(currentArea, player);
                if (portal != null && portal.TryGetComponent<Render>(out var portalRender)) 
                { 
                    HandlePortalInteraction(portal, portalRender, player, inHideout); 
                }
                else
                {
                    if (!inHideout && !inTown)
                    {
                        var transition = FindAreaTransition(currentArea, player);
                        if (transition != null && transition.TryGetComponent<Render>(out var tRender))
                        {
                            HandleTransitionInteraction(transition, tRender);
                            return;
                        }
                    }

                    ResetClickState();

                    if (inHideout)
                    {
                        var mapDevice = FindMapDevice(currentArea);
                        if (mapDevice != null && mapDevice.TryGetComponent<Render>(out var mdRender) && player.TryGetComponent<Render>(out var myRender))
                        {
                            var myPos = new Vector2(myRender.GridPosition.X, myRender.GridPosition.Y);
                            var mdPos = new Vector2(mdRender.GridPosition.X, mdRender.GridPosition.Y);
                            
                            if (Vector2.Distance(myPos, mdPos) > 150)
                            {
                                MoveTowardGrid(mdPos, mdRender.WorldPosition.Z);
                                PressAndHoldMovementKey();
                                RegisterGlobalAction();
                            }
                            else
                            {
                                ReleaseMovementKey();
                            }
                        }
                    }
                }
            }
        }
        
        // =========================================================
        //               VAAL RUINS LOGIC (Implementation)
        // =========================================================
        private void HandleVaalRuins(AreaInstance currentArea, Entity player)
        {
            var leader = FindLeaderByName(currentArea);

            if (leader != null)
            {
                _debugLeaderStatus = "Present";
                _debugTargetStatus = "Waiting at HubInteractible";
                
                _vaalTransitionStage = 0;

                Entity hubInteractible = null;
                foreach (var entity in currentArea.AwakeEntities.Values)
                {
                    if (entity != null && entity.IsValid && !string.IsNullOrEmpty(entity.Path) && 
                        entity.Path.Contains("HubInteractible", StringComparison.OrdinalIgnoreCase))
                    {
                        hubInteractible = entity;
                        break;
                    }
                }

                if (hubInteractible != null && hubInteractible.TryGetComponent<Render>(out var hiRender) && player.TryGetComponent<Render>(out var pRender))
                {
                     float dist = Vector2.Distance(new Vector2(pRender.GridPosition.X, pRender.GridPosition.Y), 
                                                   new Vector2(hiRender.GridPosition.X, hiRender.GridPosition.Y));

                     if (dist > 30)
                     {
                         if (CanPerformGlobalAction())
                         {
                             MoveTowardGrid(new Vector2(hiRender.GridPosition.X, hiRender.GridPosition.Y), hiRender.WorldPosition.Z);
                             PerformMoveClick();
                         }
                     }
                     else
                     {
                         ReleaseMovementKey();
                     }
                }
                else
                {
                     _debugTargetStatus = "Err: Interactible Not Found";
                     ReleaseMovementKey();
                }
            }
            else
            {
                _debugLeaderStatus = "ABSENT";
                _debugTargetStatus = "Running Transition Sequence";

                Entity hubTransition = null;
                foreach (var entity in currentArea.AwakeEntities.Values)
                {
                    if (entity != null && entity.IsValid && !string.IsNullOrEmpty(entity.Path) && 
                        entity.Path.Contains("HubTransition", StringComparison.OrdinalIgnoreCase))
                    {
                        hubTransition = entity;
                        break;
                    }
                }

                if (hubTransition != null && hubTransition.TryGetComponent<Render>(out var htRender) && player.TryGetComponent<Render>(out var pRender))
                {
                     float dist = Vector2.Distance(new Vector2(pRender.GridPosition.X, pRender.GridPosition.Y), 
                                                   new Vector2(htRender.GridPosition.X, htRender.GridPosition.Y));

                     if (dist > 25)
                     {
                         _debugTargetStatus = $"Moving to Transition (Dist: {dist:F0})";
                         _vaalTransitionStage = 0; 
                         if (CanPerformGlobalAction())
                         {
                             MoveTowardGrid(new Vector2(htRender.GridPosition.X, htRender.GridPosition.Y), htRender.WorldPosition.Z);
                             PerformMoveClick();
                         }
                         return;
                     }

                     ReleaseMovementKey();

                     if (!CanPerformGlobalAction()) return;

                     var gw = lastWindowRect;
                     var wp = htRender.WorldPosition;
                     var tp = new StdTuple3D<float> { X = wp.X, Y = wp.Y, Z = wp.Z };
                     var sp = Core.States.InGameStateObject.CurrentWorldInstance.WorldToScreen(tp);

                     if (sp.X <= 0 || sp.Y <= 0 || sp.X >= gw.Width || sp.Y >= gw.Height) 
                     {
                         _debugTargetStatus = "Err: Transition Off Screen";
                         return;
                     }

                     int absX = gw.X + (int)sp.X;
                     int absY = gw.Y + (int)sp.Y;

                     // === INTERACTION SEQUENCE ===
                     if (_vaalTransitionStage == 0)
                     {
                         _debugTargetStatus = "Sequence: Hovering";
                         SetCursorPos(absX, absY);
                         _vaalTransitionTimer = DateTime.Now;
                         _vaalTransitionStage = 1;
                     }
                     else if (_vaalTransitionStage == 1)
                     {
                         _debugTargetStatus = "Sequence: Waiting (200ms)";
                         SetCursorPos(absX, absY);
                         
                         if ((DateTime.Now - _vaalTransitionTimer).TotalMilliseconds >= 200)
                         {
                             mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                             mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
                             RegisterGlobalAction();
                             _vaalTransitionStage = 2;
                         }
                     }
                     else if (_vaalTransitionStage == 2)
                     {
                         _debugTargetStatus = "Sequence: Clicked. Waiting...";
                     }
                }
                else
                {
                    _debugTargetStatus = "Err: HubTransition Entity Not Found";
                }
            }
        }

        // ===== DEATH LOGIC =====
        private void CheckDeathState()
        {
            double interval = isDead ? 1.0 : 10.0;
            if ((DateTime.Now - lastDeathCheckTime).TotalSeconds < interval) return;
            lastDeathCheckTime = DateTime.Now;

            var player = Core.States.InGameStateObject.CurrentAreaInstance.Player;
            if (player.TryGetComponent<Life>(out var lifeComp))
            {
                int curHp = lifeComp.Health.Current;
                int curEs = lifeComp.EnergyShield.Current;

                if (curHp == 0 && curEs == 0)
                {
                    if (!isDead)
                    {
                        isDead = true;
                        deathTime = DateTime.Now;
                        hasClickedResurrect = false;
                        ReleaseMovementKey();
                        ResetClickState();
                        isPerformingClickSequence = false;
                    }
                }
                else
                {
                    if (isDead)
                    {
                        isDead = false;
                        portalsUsedWithoutSeeingLeader = 0; 
                        partyClickAttempts = 0;
                    }
                }
            }
        }

        private void ExecuteDeathLogic()
        {
            if ((DateTime.Now - deathTime).TotalSeconds < 0.5) return;
            if (!CanPerformGlobalAction()) return; // Wait for limit

            if (!hasClickedResurrect)
            {
                var gameUiAddr = Core.States.InGameStateObject.GameUi.Address;
                if (gameUiAddr == IntPtr.Zero) return;
                var rootUi = Read<UiElement>(gameUiAddr);
                UiElement targetParent = default;
                bool foundParent = false;

                if (rootUi.Length == 141) { targetParent = rootUi; foundParent = true; }
                else
                {
                    for (int i = 0; i < rootUi.Length; i++)
                    {
                        var child = rootUi.GetChild(i);
                        if (child.Length == 141) { targetParent = child; foundParent = true; break; }
                    }
                }

                if (foundParent && targetParent.Length > 127)
                {
                    var child127 = targetParent.GetChild(127);
                    if (child127.Length > 2)
                    {
                        var child127_2 = child127.GetChild(2);
                        if (child127_2.Length > 2)
                        {
                            var resButton = child127_2.GetChild(2);
                            var rect = GetScreenRect(resButton);
                            float clickX = (rect.Min.X + rect.Max.X) / 2.0f;
                            float clickY = rect.Max.Y - 15.0f; 

                            var gameWindow = lastWindowRect;
                            if (clickX > 0 && clickY > 0 && clickX < gameWindow.Width && clickY < gameWindow.Height)
                            {
                                if (!isHovering)
                                {
                                    SetCursorPos(gameWindow.X + (int)clickX, gameWindow.Y + (int)clickY);
                                    isHovering = true;
                                    hoverStartTime = DateTime.Now;
                                }
                                else
                                {
                                    if ((DateTime.Now - hoverStartTime).TotalMilliseconds > 100)
                                    {
                                        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                                        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
                                        RegisterGlobalAction();
                                        hasClickedResurrect = true;
                                        isHovering = false;
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        // =========================================================
        //     MODIFIED TO BE PUBLIC FOR LOOTER CLASS
        // =========================================================
        public bool MoveTowardGrid(Vector2 targetGridPos, float targetZ)
        {
            var area = Core.States.InGameStateObject.CurrentAreaInstance;
            if (area == null || !area.Player.TryGetComponent<Render>(out var myRender)) return false;

            if (_pathFinder != null)
            {
                var startNode = _pathFinder.PoeToGrid(new Vector2(myRender.GridPosition.X, myRender.GridPosition.Y));
                var endNode = _pathFinder.PoeToGrid(targetGridPos);

                var path = _pathFinder.FindPathAStar(startNode, endNode, out _, out _);

                if (path.Count > 1)
                {
                    int lookAhead = Math.Min(path.Count - 1, 3);
                    var nextNode = path[lookAhead];

                    float gx = nextNode.X * _pathFinder.GridSize + (_pathFinder.GridSize / 2f);
                    float gy = nextNode.Y * _pathFinder.GridSize + (_pathFinder.GridSize / 2f);
                    
                    float worldX = gx * GridToWorldMultiplier; 
                    float worldY = gy * GridToWorldMultiplier;
                    
                    var stdPos = new StdTuple3D<float> { X = worldX, Y = worldY, Z = targetZ };
                    var screenPos = Core.States.InGameStateObject.CurrentWorldInstance.WorldToScreen(stdPos);
                    
                    if (screenPos.X > 0 && screenPos.Y > 0 && screenPos.X < lastWindowRect.Width && screenPos.Y < lastWindowRect.Height)
                    {
                        SetCursorPos((int)lastWindowRect.X + (int)screenPos.X, (int)lastWindowRect.Y + (int)screenPos.Y);
                        return true; 
                    }
                }
            }
            
            if (_pathFinder != null) return false; 

            float wx = targetGridPos.X * GridToWorldMultiplier;
            float wy = targetGridPos.Y * GridToWorldMultiplier;
            MoveTowardScreen(new Vector3(wx, wy, targetZ));
            return true;
        }

        private void MoveTowardScreen(Vector3 worldPos)
        {
            var gameWindow = lastWindowRect;
            var stdPos = new StdTuple3D<float> { X = worldPos.X, Y = worldPos.Y, Z = worldPos.Z };
            var screenPos = Core.States.InGameStateObject.CurrentWorldInstance.WorldToScreen(stdPos);
            if (screenPos.X > 0 && screenPos.Y > 0 && screenPos.X < gameWindow.Width && screenPos.Y < gameWindow.Height)
            {
                SetCursorPos(gameWindow.X + (int)screenPos.X, gameWindow.Y + (int)screenPos.Y);
            }
        }

        private Entity? FindLeaderByName(AreaInstance currentArea)
        {
            if (string.IsNullOrWhiteSpace(Settings.TargetPlayerName)) return null;
            foreach (var entity in currentArea.AwakeEntities.Values)
            {
                if (entity?.EntityType == EntityTypes.Player && entity.IsValid &&
                    entity.TryGetComponent<Player>(out var playerComp) &&
                    playerComp.Name.Equals(Settings.TargetPlayerName, StringComparison.OrdinalIgnoreCase))
                {
                    return entity;
                }
            }
            return null;
        }

        private Entity? FindPortal(AreaInstance currentArea, Entity player)
        {
            Entity bestPortal = null;
            float minDistance = float.MaxValue;
            foreach (var entity in currentArea.AwakeEntities.Values)
            {
                if (entity == null || !entity.IsValid) continue;
                if (ignoredPortalIds.Contains(entity.Id)) continue; 
                string path = entity.Path;
                bool isPortal = path.Contains("Portal", StringComparison.OrdinalIgnoreCase) && !path.Contains("Scroll", StringComparison.OrdinalIgnoreCase) && !path.Contains("Effect", StringComparison.OrdinalIgnoreCase);
                if (!isPortal) isPortal = path.StartsWith("Metadata/MiscellaneousObjects/MultiplexPortal") || path.StartsWith("Metadata/MiscellaneousObjects/TownPortal");
                if (isPortal)
                {
                    if (player.TryGetComponent<Render>(out var pRender) && entity.TryGetComponent<Render>(out var eRender))
                    {
                         float dx = pRender.GridPosition.X - eRender.GridPosition.X;
                         float dy = pRender.GridPosition.Y - eRender.GridPosition.Y;
                         float dist = (dx*dx) + (dy*dy);
                         if (dist < minDistance) { minDistance = dist; bestPortal = entity; }
                    }
                }
            }
            return bestPortal;
        }

        private Entity? FindMapDevice(AreaInstance currentArea)
        {
            foreach (var entity in currentArea.AwakeEntities.Values)
            {
                if (entity != null && entity.IsValid && !string.IsNullOrEmpty(entity.Path))
                {
                    if (entity.Path.Contains("MapDevice", StringComparison.OrdinalIgnoreCase))
                    {
                        return entity;
                    }
                }
            }
            return null;
        }

        private Entity? FindAreaTransition(AreaInstance currentArea, Entity player)
        {
            Entity bestEnt = null;
            float minDistance = float.MaxValue;
            
            foreach (var entity in currentArea.AwakeEntities.Values)
            {
                if (entity == null || !entity.IsValid || string.IsNullOrEmpty(entity.Path)) continue;
                
                if (entity.Path.Contains("AreaTransition", StringComparison.OrdinalIgnoreCase))
                {
                    if (entity.TryGetComponent<Targetable>(out var targetable))
                    {
                        if (!targetable.IsTargetable) continue;
                    }

                    if (player.TryGetComponent<Render>(out var pRender) && entity.TryGetComponent<Render>(out var eRender))
                    {
                         float dx = pRender.GridPosition.X - eRender.GridPosition.X;
                         float dy = pRender.GridPosition.Y - eRender.GridPosition.Y;
                         float dist = (dx*dx) + (dy*dy);
                         if (dist < minDistance) { minDistance = dist; bestEnt = entity; }
                    }
                }
            }
            return bestEnt;
        }

        // =========================================================
        //     INTERACTION HANDLERS (With Rate Limiting)
        // =========================================================

        private void HandleTransitionInteraction(Entity transitionEntity, Render tRender)
        {
            if (transitionEntity.Id != targetPortalId) 
            { 
                ResetClickState(); 
                targetPortalId = transitionEntity.Id;
                _lastTransitionClickTime = DateTime.MinValue;
                _transitionClickStage = 0; 
            }

            // Global Limit Check
            if (!CanPerformGlobalAction()) return;

            if (!Settings.HumanizedClicks)
            {
                var gw = lastWindowRect;
                var wp = tRender.WorldPosition;
                var tp = new StdTuple3D<float> { X = wp.X, Y = wp.Y, Z = wp.Z + 5.0f };
                var sp = Core.States.InGameStateObject.CurrentWorldInstance.WorldToScreen(tp);
                if (sp.X > 0 && sp.Y > 0 && sp.X < gw.Width && sp.Y < gw.Height)
                {
                    SetCursorPos(gw.X + (int)sp.X, gw.Y + (int)sp.Y);
                    mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
                    RegisterGlobalAction();
                    _lastTransitionClickTime = DateTime.Now; 
                }
                return;
            }

            if ((DateTime.Now - _lastTransitionClickTime).TotalMilliseconds < 500) return;

            var gameWindow = lastWindowRect;
            var worldPos = tRender.WorldPosition;
            var targetWorldPos = new StdTuple3D<float> { X = worldPos.X, Y = worldPos.Y, Z = worldPos.Z + 5.0f }; 
            var screenPos = Core.States.InGameStateObject.CurrentWorldInstance.WorldToScreen(targetWorldPos);
            
            if (screenPos.X <= 0 || screenPos.Y <= 0 || screenPos.X >= gameWindow.Width || screenPos.Y >= gameWindow.Height) 
            { 
                ResetClickState(); 
                _transitionClickStage = 0;
                return; 
            }

            int absX = gameWindow.X + (int)screenPos.X; 
            int absY = gameWindow.Y + (int)screenPos.Y;
            SetCursorPos(absX, absY);

            if (_transitionClickStage == 0) // Hover Start
            {
                _transitionClickStage = 1;
                _transitionStageStartTime = DateTime.Now;
            }
            else if (_transitionClickStage == 1) // Wait 150ms
            {
                if ((DateTime.Now - _transitionStageStartTime).TotalMilliseconds > 150)
                {
                    mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                    RegisterGlobalAction();
                    _transitionClickStage = 2;
                    _transitionStageStartTime = DateTime.Now;
                }
            }
            else if (_transitionClickStage == 2) // Hold 80ms
            {
                if ((DateTime.Now - _transitionStageStartTime).TotalMilliseconds > 80)
                {
                    mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
                    RegisterGlobalAction();
                    _lastTransitionClickTime = DateTime.Now; 
                    _transitionClickStage = 3; 
                }
            }
        }

        private void HandlePortalInteraction(Entity portalEntity, Render portalRender, Entity player, bool inHideout)
        {
            if (portalEntity.Id != targetPortalId) { ResetClickState(); targetPortalId = portalEntity.Id; }

            // Calculate Screen Pos (Needed for all stages)
            var gameWindow = lastWindowRect;
            var worldPos = portalRender.WorldPosition;
            var targetWorldPos = new StdTuple3D<float> { X = worldPos.X, Y = worldPos.Y, Z = worldPos.Z + 85.0f };
            var screenPos = Core.States.InGameStateObject.CurrentWorldInstance.WorldToScreen(targetWorldPos);

            if (screenPos.X <= 0 || screenPos.Y <= 0 || screenPos.X >= gameWindow.Width || screenPos.Y >= gameWindow.Height) 
            { 
                ResetClickState(); 
                return; 
            }
            
            int absX = gameWindow.X + (int)screenPos.X; int absY = gameWindow.Y + (int)screenPos.Y;

            // --- HIDEOUT RETRY LOGIC (New) ---
            if (inHideout)
            {
                // Stage 0: Initial Click
                if (_hideoutPortalStage == 0)
                {
                    SetCursorPos(absX, absY);
                    if (!CanPerformGlobalAction()) return;

                    if (!Settings.HumanizedClicks)
                    {
                        PerformClick(portalEntity, player, portalRender);
                        _hideoutPortalStage = 1;
                        _hideoutPortalTimer = DateTime.Now;
                        return;
                    }

                    if (!isHovering) { isHovering = true; hoverStartTime = DateTime.Now; }
                    else
                    {
                        if ((DateTime.Now - hoverStartTime).TotalMilliseconds > 70) 
                        { 
                            PerformClick(portalEntity, player, portalRender); 
                            _hideoutPortalStage = 1;
                            _hideoutPortalTimer = DateTime.Now;
                            hoverStartTime = DateTime.Now.AddMilliseconds(-30); 
                        }
                    }
                }
                // Stage 1: Wait 250ms
                else if (_hideoutPortalStage == 1)
                {
                    if ((DateTime.Now - _hideoutPortalTimer).TotalMilliseconds > 250)
                    {
                        SetCursorPos(absX, absY); // Re-center
                        _hideoutPortalStage = 2;
                        _hideoutPortalTimer = DateTime.Now;
                    }
                }
                // Stage 2: Wait 200ms -> Click (Retry 1)
                else if (_hideoutPortalStage == 2)
                {
                    SetCursorPos(absX, absY);
                    if ((DateTime.Now - _hideoutPortalTimer).TotalMilliseconds > 200)
                    {
                        PerformClick(portalEntity, player, portalRender);
                        _hideoutPortalStage = 3;
                        _hideoutPortalTimer = DateTime.Now;
                    }
                }
                // Stage 3: Wait 250ms
                else if (_hideoutPortalStage == 3)
                {
                    if ((DateTime.Now - _hideoutPortalTimer).TotalMilliseconds > 250)
                    {
                        SetCursorPos(absX, absY); // Re-center
                        _hideoutPortalStage = 4;
                        _hideoutPortalTimer = DateTime.Now;
                    }
                }
                // Stage 4: Wait 200ms -> Click (Retry 2)
                else if (_hideoutPortalStage == 4)
                {
                    SetCursorPos(absX, absY);
                    if ((DateTime.Now - _hideoutPortalTimer).TotalMilliseconds > 200)
                    {
                        PerformClick(portalEntity, player, portalRender);
                        _hideoutPortalStage = 5; // Done
                    }
                }
                // Stage 5: Finished sequence (Do nothing)
                return;
            }

            // --- STANDARD LOGIC (Map/Town) ---
            if (!CanPerformGlobalAction()) return;
            SetCursorPos(absX, absY);

            if (!Settings.HumanizedClicks)
            {
                PerformClick(portalEntity, player, portalRender);
                return;
            }

            if (!isHovering) { isHovering = true; hoverStartTime = DateTime.Now; }
            else
            {
                double hoverDuration = (DateTime.Now - hoverStartTime).TotalMilliseconds;
                if (hoverDuration > 70) { PerformClick(portalEntity, player, portalRender); hoverStartTime = DateTime.Now.AddMilliseconds(-30); }
            }
        }

        private void PerformClick(Entity portalEntity, Entity player, Render portalRender)
        {
            // IMPORTANT: PerformClick is called by logic that already checked limits.
            // But we register the action here to restart the cooldown.
            bool isClose = false;
            if (player.TryGetComponent<Render>(out var pRender))
            {
                var pPos = new Vector2(pRender.GridPosition.X, pRender.GridPosition.Y);
                var tPos = new Vector2(portalRender.GridPosition.X, portalRender.GridPosition.Y);
                if (Vector2.Distance(pPos, tPos) < 30) isClose = true;
            }
            mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
            mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
            RegisterGlobalAction(); 

            if (isClose)
            {
                clicksOnSamePortal++;
                if (clicksOnSamePortal == 1) { portalsUsedWithoutSeeingLeader++; lastPortalEntryTime = DateTime.Now; }
                if (clicksOnSamePortal > 15) { ignoredPortalIds.Add(portalEntity.Id); ResetClickState(); }
            }
        }

        private void ResetClickState() { 
            isHovering = false; 
            hoverStartTime = DateTime.MaxValue; 
            clicksOnSamePortal = 0; 
            _hideoutPortalStage = 0; // Reset retry stage
        }
        
        private void PressAndHoldMovementKey() { if (!isMovementKeyPressed && !string.IsNullOrEmpty(Settings.KeyToPress)) { keybd_event((byte)char.ToUpper(Settings.KeyToPress[0]), 0, KEYEVENTF_KEYDOWN, UIntPtr.Zero); isMovementKeyPressed = true; } }
        public void ReleaseMovementKey() { if (isMovementKeyPressed && !string.IsNullOrEmpty(Settings.KeyToPress)) { keybd_event((byte)char.ToUpper(Settings.KeyToPress[0]), 0, KEYEVENTF_KEYUP, UIntPtr.Zero); isMovementKeyPressed = false; } }
        
        public void PerformMoveClick()
        {
            if (!string.IsNullOrEmpty(Settings.KeyToPress))
            {
                byte key = (byte)char.ToUpper(Settings.KeyToPress[0]);
                keybd_event(key, 0, KEYEVENTF_KEYDOWN, UIntPtr.Zero);
                keybd_event(key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                RegisterGlobalAction(); 
                isMovementKeyPressed = false;
            }
        }

        private void HandleToggleKey() { bool p = (GetAsyncKeyState(Settings.ToggleKey) & 0x8000) != 0; if (p && !wasToggleKeyPressed) Settings.IsEnabled = !Settings.IsEnabled; wasToggleKeyPressed = p; }
        private static void EnsureProcessHandle()
        {
            int pid = (int)Core.Process.Pid;
            if (ProcessHandle == IntPtr.Zero)
            {
                ProcessHandle = NativeWrapper.OpenProcess(ProcessAccessFlags.Read, pid);
                _handlePid = pid;
                return;
            }
            if (_handlePid != pid)
            {
                CloseAndResetHandle();
                ProcessHandle = NativeWrapper.OpenProcess(ProcessAccessFlags.Read, pid);
                _handlePid = pid;
            }
        }
        private static void CloseAndResetHandle()
        {
            if (ProcessHandle != IntPtr.Zero)
            {
                CloseHandle(ProcessHandle);
                ProcessHandle = IntPtr.Zero;
            }
            _handlePid = 0;
        }
        public static T Read<T>(IntPtr address) where T : unmanaged
        {
            if (address == IntPtr.Zero) return default;
            EnsureProcessHandle();
            T result = default;
            NativeWrapper.ReadProcessMemory(ProcessHandle, address, ref result);
            return result;
        }
        private string ReadWideString(IntPtr address, int length)
        {
            if (address == IntPtr.Zero || length <= 0) return string.Empty;
            byte[] buffer = new byte[length * 2];
            NativeWrapper.ReadProcessMemoryArray(ProcessHandle, address, buffer);
            return Encoding.Unicode.GetString(buffer);
        }
        private void UpdateGlobalScale()
        {
            var curWindow = Core.Process.WindowArea;
            var gameUiAddr = Core.States.InGameStateObject.GameUi.Address;
            float refWidth = 2560f;
            float refHeight = 1600f;
            if (gameUiAddr != IntPtr.Zero)
            {
                var rootUi = Read<UiElement>(gameUiAddr);
                if (rootUi.UiElementBase.UnscaledSize.X > 0 && rootUi.UiElementBase.UnscaledSize.Y > 0)
                {
                    refWidth = rootUi.UiElementBase.UnscaledSize.X;
                    refHeight = rootUi.UiElementBase.UnscaledSize.Y;
                }
            }
            if (curWindow.Width != lastWindowRect.Width || curWindow.Height != lastWindowRect.Height || 
                curWindow.X != lastWindowRect.X || curWindow.Y != lastWindowRect.Y ||
                Math.Abs(globalScaleX - (curWindow.Width / refWidth)) > 0.001f)
            {
                lastWindowRect = curWindow;
                globalScaleX = curWindow.Width / refWidth;
                globalScaleY = curWindow.Height / refHeight;
            }
        }
        private (Vector2 Min, Vector2 Max) GetScreenRect(UiElement el)
        {
            var pos = GetFinalTopLeft(el.UiElementBase);
            var scale = ComputeScalePair(el.UiElementBase);
            var size = new Vector2(
                el.UiElementBase.UnscaledSize.X * scale.X,
                el.UiElementBase.UnscaledSize.Y * scale.Y
            );
            return (pos, pos + size);
        }
        private Vector2 GetFinalTopLeft(UiElementBaseOffset leaf)
        {
            Vector2 pos = Vector2.Zero;
            UiElementBaseOffset cur = leaf;
            int guard = 0;
            IntPtr last = IntPtr.Zero;
            while (true)
            {
                var scale = ComputeScalePair(cur);
                pos += new Vector2(cur.RelativePosition.X * scale.X, cur.RelativePosition.Y * scale.Y);
                if (UiElementBaseFuncs.ShouldModifyPos(cur.Flags)) 
                {
                     pos += new Vector2(cur.PositionModifier.X * scale.X, cur.PositionModifier.Y * scale.Y);
                }
                if (cur.ParentPtr == IntPtr.Zero || cur.ParentPtr == last || ++guard > 64) break;
                last = cur.Self;
                cur = Read<UiElement>(cur.ParentPtr).UiElementBase;
            }
            return pos;
        }
        private Vector2 ComputeScalePair(UiElementBaseOffset uiBase)
        {
            float sx = globalScaleX;
            float sy = globalScaleY;
            Vector2 pair;
            switch (uiBase.ScaleIndex)
            {
                case 0: pair = new Vector2(sx, sx); break;
                case 1: pair = new Vector2(sy, sy); break;
                case 2: float s = Math.Min(sx, sy); pair = new Vector2(s, s); break;
                default: pair = new Vector2(sx, sy); break;
            }
            return pair * uiBase.LocalScaleMultiplier;
        }

        private void DrawCircleOnGround(Render r, float radius, Vector4 color) 
        {
            var drawList = ImGui.GetBackgroundDrawList();
            var world = Core.States.InGameStateObject.CurrentWorldInstance;
            if (world == null) return;
            for (int i = 0; i < 36; i++)
            {
                float a1 = (float)(i * 10 * Math.PI / 180);
                float a2 = (float)((i + 1) * 10 * Math.PI / 180);
                Vector3 p1 = new Vector3(r.WorldPosition.X + (float)Math.Cos(a1) * radius * 1.087f, r.WorldPosition.Y + (float)Math.Sin(a1) * radius * 1.087f, r.WorldPosition.Z);
                Vector3 p2 = new Vector3(r.WorldPosition.X + (float)Math.Cos(a2) * radius * 1.087f, r.WorldPosition.Y + (float)Math.Sin(a2) * radius * 1.087f, r.WorldPosition.Z);
                var s1 = world.WorldToScreen(new StdTuple3D<float>{X=p1.X, Y=p1.Y, Z=p1.Z});
                var s2 = world.WorldToScreen(new StdTuple3D<float>{X=p2.X, Y=p2.Y, Z=p2.Z});
                if (s1.X > 0 && s2.X > 0) drawList.AddLine(new Vector2(s1.X, s1.Y), new Vector2(s2.X, s2.Y), ImGui.ColorConvertFloat4ToU32(color), 2f);
            }
        }

        [StructLayout(LayoutKind.Explicit, Pack = 1)]
        public struct UiElement
        {
            [FieldOffset(0x000)] public UiElementBaseOffset UiElementBase;
            public IntPtr Address => UiElementBase.Self; 
            public int Length
            {
                get
                {
                    var vector = UiElementBase.ChildrensPtr;
                    if (vector.First == IntPtr.Zero || vector.Last == IntPtr.Zero) return 0;
                    long bytes = vector.Last.ToInt64() - vector.First.ToInt64();
                    int stride = IntPtr.Size;
                    if (bytes <= 0 || (bytes % stride) != 0) return 0;
                    return (int)(bytes / stride);
                }
            }
            public bool IsVisible => UiElementBaseFuncs.IsVisibleChecker(UiElementBase.Flags);
            public UiElement GetChild(int index)
            {
                var vector = UiElementBase.ChildrensPtr;
                if (index < 0 || index >= Length) return default;
                var addr = Read<IntPtr>(vector.First + (index * IntPtr.Size));
                return Read<UiElement>(addr);
            }
        }
    }

    // =========================================================
    //               INTEGRATED LOOTER CLASS
    // =========================================================
    public class Looter
    {
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int X, int Y);
        [DllImport("user32.dll")] private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint cButtons, UIntPtr dwExtraInfo);

        public int Stage = 0;
        private DateTime _timer = DateTime.MinValue;
        private DateTime _stageStartTime = DateTime.MinValue; 
        private int _retries = 0;
        private uint _lockedId = 0;
        private HashSet<uint> _blacklist = new HashSet<uint>();

        public void Reset() { Stage = 0; _retries = 0; _lockedId = 0; }

        public bool Run(FollowBot bot, Vector2 botGrid, Vector2 leaderGrid, float gridLootRadius)
        {
            if (!bot.Settings.EnableLooting) return false;
            var area = Core.States.InGameStateObject.CurrentAreaInstance;

            if (area.AwakeEntities.Count == 0) _blacklist.Clear();

            if (Stage == 1)
            {
                var item = area.AwakeEntities.Values.FirstOrDefault(e => e.Id == _lockedId && e.IsValid);

                if (item != null && item.TryGetComponent<Render>(out var iRender))
                {
                    Vector2 itemGrid = new Vector2(iRender.GridPosition.X, iRender.GridPosition.Y);
                    
                    // Priority 1: If leader moves away, abort immediately
                    if (Vector2.Distance(leaderGrid, itemGrid) > gridLootRadius)
                    {
                        Reset();
                        return false;
                    }

                    // Priority 2: Wall/Stuck Timeout
                    if ((DateTime.Now - _stageStartTime).TotalSeconds > bot.Settings.LootTimeoutSeconds)
                    {
                        _blacklist.Add(_lockedId);
                        Reset();
                        return false;
                    }

                    // Priority 3: Interact or Approach
                    float distToItem = Vector2.Distance(botGrid, itemGrid);
                    
                    // If we are further than our safe distance, approach it using movement key
                    if (distToItem > bot.Settings.LootGridRadius)
                    {
                        if ((DateTime.Now - _timer).TotalMilliseconds >= 250) // Movement tick rate
                        {
                            bot.MoveTowardGrid(itemGrid, iRender.WorldPosition.Z);
                            bot.PerformMoveClick();
                            _timer = DateTime.Now;
                        }
                    }
                    // If we are close enough, stop moving and click it
                    else
                    {
                        bot.ReleaseMovementKey(); 
                        
                        if ((DateTime.Now - _timer).TotalMilliseconds >= bot.Settings.LootHoverDelay)
                        {
                            ClickItem(iRender);
                            _retries++;
                            _timer = DateTime.Now;

                            if (_retries >= bot.Settings.MaxLootRetries)
                            {
                                _blacklist.Add(_lockedId);
                                Reset();
                            }
                        }
                    }
                    return true; 
                }
                Reset(); 
            }

            var best = area.AwakeEntities.Values
                .Where(e => e.Path.Contains("Metadata/MiscellaneousObjects/WorldItem") && e.IsValid)
                .Where(e => !_blacklist.Contains(e.Id))
                .Select(e => new { e, R = e.TryGetComponent<Render>(out var r) ? r : null })
                .Where(x => x.R != null)
                .Select(x => new { x.e, x.R, ItemGrid = new Vector2(x.R!.GridPosition.X, x.R!.GridPosition.Y) })
                .Where(x => Vector2.Distance(leaderGrid, x.ItemGrid) <= gridLootRadius) 
                .OrderBy(x => Vector2.Distance(botGrid, x.ItemGrid)) 
                .FirstOrDefault(x => bot.IsPathClear(x.ItemGrid)); 

            if (best != null)
            {
                // Assign locked item, reset timers, and begin Stage 1
                _lockedId = best.e.Id;
                _stageStartTime = DateTime.Now; 
                _timer = DateTime.Now;
                Stage = 1;
                _retries = 0;
                return true;
            }
            return false;
        }

        private void ClickItem(Render r)
        {
            var sp = Core.States.InGameStateObject.CurrentWorldInstance.WorldToScreen(
                new StdTuple3D<float> { X = r.WorldPosition.X, Y = r.WorldPosition.Y, Z = r.WorldPosition.Z });
            
            if (sp.X > 0)
            {
                SetCursorPos(Core.Process.WindowArea.X + (int)sp.X, Core.Process.WindowArea.Y + (int)sp.Y);
                mouse_event(0x02, 0, 0, 0, UIntPtr.Zero); 
                mouse_event(0x04, 0, 0, 0, UIntPtr.Zero); 
            }
        }
    }
}