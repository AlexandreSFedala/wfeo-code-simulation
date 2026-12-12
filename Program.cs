using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Numerics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Raylib_cs;

namespace SmartPlatform
{
    public enum AgentState { WalkingToPlatform, Waiting, Boarding, OnTrain, AlightingDoor, AlightingExit, Done, Abandoned }
    public enum TrainState { Moving, Arriving, DoorsOpen }

    class Program
    {
        public const int NUM_STATIONS = 14;
        public const int NUM_CARS = 8;
        public const int NUM_TRAINS = 3;
        public const int COMFORT_CAPACITY = 70; 
        public const int CRUSH_CAPACITY = 120;
        public const int CAR_HEIGHT = 54;
        public const int DOOR_WIDTH = 22;
        public const float DWELL_TIME_SCALE = 10.0f;
        public const float MAX_CLEARANCE_SECONDS = 45.0f;
        
        public const int WIDTH = 1860;
        public const int HEIGHT = 735;
        public const int FPS = 45;
        public static readonly int MAX_DWELL_TICKS = (int)((MAX_CLEARANCE_SECONDS / DWELL_TIME_SCALE) * FPS);

        public const int CELL_SIZE = 35;
        public const int GRID_W = 1000;
        public const int GRID_H = 30;

        static int globalSeed = 42;
        public static ThreadLocal<Random> tlRnd = new ThreadLocal<Random>(() => new Random(Interlocked.Increment(ref globalSeed)));
        public static float RandomFloat(float min, float max) => min + (float)tlRnd.Value!.NextDouble() * (max - min);
        public static int RandomInt(int min, int max) => tlRnd.Value!.Next(min, max);
        public static int RandomInt(int max) => tlRnd.Value!.Next(max);

        public static Color C_BG = new Color(20, 24, 33, 255);
        public static Color C_TRACK = new Color(13, 16, 22, 255);
        public static Color C_PLATFORM = new Color(72, 78, 92, 255);
        public static Color C_CONCOURSE = new Color(45, 50, 62, 255);
        public static Color C_TRAIN = new Color(212, 218, 228, 255);
        public static Color C_TRAIN_SEL = new Color(186, 220, 255, 255);
        public static Color C_DOOR_OPEN = new Color(22, 27, 35, 255);
        public static Color C_DOOR_CLOSED = new Color(100, 108, 122, 255);
        public static Color C_UI = new Color(242, 245, 250, 255);

        public static Color C_AGENT_WAIT = new Color(226, 232, 240, 255);
        public static Color C_AGENT_BOARD = new Color(52, 211, 153, 255);
        public static Color C_AGENT_ALIGHT = new Color(248, 113, 113, 255);

        public static Color LED_GREEN = new Color(34, 197, 94, 255);
        public static Color LED_YELLOW = new Color(234, 179, 8, 255);
        public static Color LED_RED = new Color(239, 68, 68, 255);
        public static Color LED_BLUE = new Color(59, 130, 246, 255);
        public static Color LED_OFF = new Color(55, 60, 72, 255);

        public static float CircularMinutesDiff(float m1, float m2)
        {
            float diff = MathF.Abs((m1 % 1440.0f) - (m2 % 1440.0f));
            return MathF.Min(diff, 1440.0f - diff);
        }

        static void Main(string[] args)
        {
            Raylib.SetConfigFlags(ConfigFlags.Msaa4xHint | ConfigFlags.HighDpiWindow);
            Raylib.InitWindow(WIDTH, HEIGHT, "Smart Platform Simulation");
            Raylib.SetTargetFPS(FPS);

            Simulation sim = new Simulation();
            while (!Raylib.WindowShouldClose()) { sim.Update(); sim.Draw(); }

            Raylib.CloseWindow();
            sim.ExportCSV();
        }
    }

    public class Slider
    {
        public Rectangle rect; public string label; public float minVal, maxVal, value; public bool dragging = false;
        public Slider(float x, float y, float w, string lbl, float initVal, float min = 0f, float max = 1f) {
            rect = new Rectangle(x, y, w, 7); label = lbl; minVal = min; maxVal = max; value = initVal;
        }
        public bool HandleEvent(Vector2 mousePos, bool mousePressed, bool mouseDown, bool mouseReleased) {
            bool changed = false; Rectangle hitBox = new Rectangle(rect.X - 7, rect.Y - 4, rect.Width + 14, rect.Height + 8);
            if (mousePressed && Raylib.CheckCollisionPointRec(mousePos, hitBox)) { dragging = true; changed = UpdateFromMouse(mousePos.X); }
            else if (mouseReleased) dragging = false;
            else if (mouseDown && dragging) changed = UpdateFromMouse(mousePos.X);
            return changed;
        }
        private bool UpdateFromMouse(float mx) {
            float ratio = Math.Clamp((mx - rect.X) / rect.Width, 0f, 1f);
            float newVal = MathF.Round(minVal + ratio * (maxVal - minVal), 2);
            if (newVal != value) { value = newVal; return true; }
            return false;
        }
        public void Draw() {
            Raylib.DrawText($"{label}: {value:F2}", (int)rect.X, (int)rect.Y - 16, 10, Program.C_UI);
            Raylib.DrawRectangleRounded(rect, 0.5f, 4, new Color(65, 75, 92, 255));
            int fillW = (int)(((value - minVal) / (maxVal - minVal)) * rect.Width);
            Raylib.DrawRectangleRounded(new Rectangle(rect.X, rect.Y, fillW, rect.Height), 0.5f, 4, new Color(59, 130, 246, 255));
            Raylib.DrawCircle((int)(rect.X + fillW), (int)(rect.Y + rect.Height / 2), 6, new Color(248, 250, 252, 255));
        }
    }

    public class HistoryRecord { public float timeMin, rate; public int alighted, arrivingPax; }

    public class Car
    {
        public int trainIndex, index, length, doorCooldown = 0;
        public float x, y;
        public List<Agent> passengers = new List<Agent>();
        public volatile int passengerCount = 0;

        public float weightKg = 0f;
        public int irBoardedTotal = 0, irAlightedTotal = 0, irCalibratedNet = 0, irDriftCorrected = 0, recalibrationCount = 0;
        public List<HistoryRecord>[] sharedHistory;
        public int arrivingPaxSnapshot = 0, tempAlighted = 0, tempBoarded = 0;

        public Car(int tIdx, int idx, int len, List<HistoryRecord>[] fleetCarHistory) {
            trainIndex = tIdx; index = idx; length = len; sharedHistory = fleetCarHistory;
        }

        public void RecordIrBoarding() {
            irBoardedTotal++;
            int delta = (passengerCount > Program.COMFORT_CAPACITY && Program.RandomFloat(0, 1) < 0.12f) ? (Program.RandomInt(2) == 0 ? 0 : 2) : 1;
            irCalibratedNet += delta;
        }

        public void RecordIrAlighting() {
            irAlightedTotal++;
            int delta = Program.RandomFloat(0, 1) < 0.08f ? (Program.RandomInt(2) == 0 ? 0 : 2) : 1;
            irCalibratedNet = Math.Max(0, irCalibratedNet - delta);
        }

        public void RecalibrateSensors() {
            if (weightKg < 40.0f && irCalibratedNet != 0) {
                irDriftCorrected += Math.Abs(irCalibratedNet); irCalibratedNet = 0; recalibrationCount++; return;
            }
            int minPossible = (int)Math.Floor(weightKg / 105.0f), maxPossible = (int)Math.Ceiling(weightKg / 52.0f);
            if (irCalibratedNet < minPossible) { irDriftCorrected += minPossible - irCalibratedNet; irCalibratedNet = minPossible; recalibrationCount++; }
            else if (irCalibratedNet > maxPossible) { irDriftCorrected += irCalibratedNet - maxPossible; irCalibratedNet = maxPossible; recalibrationCount++; }
        }

        public float GetFusedPassengerEstimate() => 0.55f * Math.Max(0, irCalibratedNet) + 0.45f * (weightKg / 78.0f);

        public (float rate, float weight) PredictAlightRate(int stIdx, float queryTimeMin, float sigmaMin = 75f) {
            var records = sharedHistory[stIdx];
            if (records.Count == 0) return (0f, 0f);
            float weightedSum = 0f, weightSum = 0f, invDenom = -0.5f / (sigmaMin * sigmaMin);
            for (int i = 0; i < records.Count; i++) {
                var rec = records[i];
                float diff = Program.CircularMinutesDiff(queryTimeMin, rec.timeMin);
                if (diff > 720f) diff = 1440f - diff;
                float w = MathF.Exp(diff * diff * invDenom);
                if (w > 0.02f) { weightedSum += w * rec.rate; weightSum += w; }
            }
            return weightSum < 1e-6f ? (0f, 0f) : (weightedSum / weightSum, weightSum);
        }
    }

    public class Train
    {
        public int index;
        public TrainState state = TrainState.Moving;
        public float x, y;
        public int targetStation;
        public int currentDwellTicks = 0, lastActiveTick = 0, tunnelWaitFrames = 0, loopsCompleted = 0;
        public bool signalHold = false;
        public List<Car> cars = new List<Car>();

        public Train(int idx, float startX, float startY, int startTargetSt, int carLength, List<HistoryRecord>[][] fleetHistory)
        {
            index = idx; x = startX; y = startY; targetStation = startTargetSt;
            for (int c = 0; c < Program.NUM_CARS; c++) {
                cars.Add(new Car(idx, c, carLength, fleetHistory[c]));
            }
        }
    }

    public class Station
    {
        public int index, width, platformH = 140, concourseH = 72;
        public float x, y, entranceX, entranceY;
        public string zoneType, entranceType;
        public Color[] ledColors = new Color[Program.NUM_CARS];
        public List<float> clearTimes = new List<float>();

        public int[] carQueues = new int[Program.NUM_CARS];
        public int[] leftQueues = new int[Program.NUM_CARS];
        public int[] rightQueues = new int[Program.NUM_CARS];

        public Train? dockedTrain = null;
        public Train? approachingTrain = null;
        public bool isAwake = false;

        public Station(int idx, float px, float py, int w, string zone, string eType) {
            index = idx; x = px; y = py; width = w; zoneType = zone; entranceType = eType;
            entranceY = y + platformH + concourseH - 10;
            entranceX = eType == "LEFT" ? x + 26 : (eType == "CENTER" ? x + width / 2f : x + width - 26);
            for (int c = 0; c < Program.NUM_CARS; c++) ledColors[c] = Program.LED_OFF;
        }
    }

    public class Agent
    {
        public float x, y, exitX, exitY, targetX, targetY, spawnX;
        public int stationIdx, destStationIdx, targetCar, queueSide, groupSize;
        public float mass, radius, baseSpeed, walkCostPerPx, organisation, selflessness, crowdSensitivity;
        public bool noticesLed, impaired;
        public int trainsMissed = 0, maxMissedTrains, rethinkTimer, balkDelay = 0;
        public AgentState state;
        public Color color;
        public Car? currentCar = null;

        public Agent(float x, float y, int sIdx, int dIdx, Dictionary<string, float> simParams, bool isRushHour)
        {
            this.x = x; this.y = y; spawnX = x; stationIdx = sIdx; destStationIdx = dIdx;
            
            float groupRoll = Program.RandomFloat(0, 1);
            if (isRushHour) {
                if (groupRoll < 0.02f) { groupSize = 3; radius = 9f; }
                else if (groupRoll < 0.05f) { groupSize = 2; radius = 7f; }
                else { groupSize = 1; radius = 4f; }
            } else {
                if (groupRoll < 0.15f) { groupSize = 3; radius = 9f; }
                else if (groupRoll < 0.35f) { groupSize = 2; radius = 7f; }
                else { groupSize = 1; radius = 4f; }
            }

            mass = Program.RandomFloat(52f, 105f) * groupSize;
            queueSide = Program.RandomInt(2) == 0 ? -1 : 1;
            crowdSensitivity = Program.RandomFloat(0.8f, 1.35f);
            
            float roll = Program.RandomFloat(0f, 1f);
            maxMissedTrains = roll < 0.3f ? 1 : (roll < 0.9f ? 2 : 3);
            rethinkTimer = Program.RandomInt(45, 120);
            
            SyncCulture(simParams);
            state = AgentState.WalkingToPlatform;
            targetX = x; targetY = y; exitX = x; exitY = y;
            color = Program.C_AGENT_WAIT;
        }

        public void SyncCulture(Dictionary<string, float> p)
        {
            organisation = Math.Clamp(p["organisation"] + Program.RandomFloat(-0.1f, 0.1f), 0f, 1f);
            selflessness = Math.Clamp(p["selflessness"] + Program.RandomFloat(-0.15f, 0.15f), 0f, 1f);
            noticesLed = Program.RandomFloat(0f, 1f) < p["awareness"];
            impaired = Program.RandomFloat(0f, 1f) < p["impaired"];

            if (impaired) { baseSpeed = Program.RandomFloat(0.65f, 0.95f); walkCostPerPx = Program.RandomFloat(3.0f, 4.2f); }
            else { baseSpeed = Program.RandomFloat(1.25f, 2.05f); walkCostPerPx = Program.RandomFloat(0.95f, 1.35f); }
            if (groupSize > 1) baseSpeed *= 0.85f;
        }

        public float GetDoorClearHalfWidth() => organisation * 14.0f;

        public void ChooseDoor(Station st, bool smartActive, int carLength)
        {
            bool hasLeds = false;
            for (int i = 0; i < st.ledColors.Length; i++) if (st.ledColors[i].A > 0 && !st.ledColors[i].Equals(Program.LED_OFF)) { hasLeds = true; break; }
            bool guided = smartActive && hasLeds && noticesLed;
            
            int bestCar = 0; float lowestCost = float.MaxValue;

            if (!guided) {
                for (int i = 0; i < Program.NUM_CARS; i++) {
                    float doorX = st.x + (i * carLength) + (carLength / 2f);
                    float walkCost = MathF.Abs(x - doorX) * walkCostPerPx;
                    float naturalQueueCost = st.carQueues[i] * 12f * crowdSensitivity; 
                    float cost = walkCost + naturalQueueCost + Program.RandomFloat(-10f, 10f);
                    if (cost < lowestCost) { lowestCost = cost; bestCar = i; }
                }
            }
            else {
                float impatience = Math.Clamp((1.0f - selflessness) + Program.RandomFloat(-0.1f, 0.1f), 0f, 1.2f);
                for (int i = 0; i < Program.NUM_CARS; i++) {
                    float doorX = st.x + (i * carLength) + (carLength / 2f);
                    float walkCost = MathF.Abs(x - doorX) * walkCostPerPx;
                    float ledCost = 0f;
                    
                    if (st.ledColors[i].Equals(Program.LED_YELLOW)) ledCost = 145f * crowdSensitivity;
                    else if (st.ledColors[i].Equals(Program.LED_RED)) ledCost = 420f * crowdSensitivity;
                    else if (st.ledColors[i].Equals(Program.LED_BLUE)) ledCost = (30f * crowdSensitivity) + (195f * impatience);

                    float queueCost = st.carQueues[i] * 14f * crowdSensitivity;
                    float cost = walkCost + ledCost + queueCost + Program.RandomFloat(-14f, 14f);
                    if (cost < lowestCost) { lowestCost = cost; bestCar = i; }
                }
            }

            targetCar = bestCar;
            queueSide = st.leftQueues[bestCar] <= st.rightQueues[bestCar] ? -1 : 1;
            
            float targetDoorX = st.x + (bestCar * carLength) + (carLength / 2f);
            targetX = targetDoorX + queueSide * (GetDoorClearHalfWidth() + Program.RandomFloat(1f, 13f));
            targetY = st.y + Program.RandomFloat(18f, 62f);
        }

        public void ClampToStation(Station st)
        {
            x = Math.Clamp(x, st.x + radius + 3, st.x + st.width - radius - 3);
            y = Math.Clamp(y, st.y + 8, st.y + st.platformH + st.concourseH - 6);
        }

        public void UpdateAgent(List<Agent>[] grid, List<Station> stations, int carLength, float time, bool smartActive)
        {
            if (state == AgentState.OnTrain || state == AgentState.Done || state == AgentState.Abandoned) return;
            
            Station st = stations[state == AgentState.AlightingDoor || state == AgentState.AlightingExit ? destStationIdx : stationIdx];
            if (!st.isAwake && state != AgentState.WalkingToPlatform) return;

            Train? docked = st.dockedTrain;
            float doorX = st.x + (targetCar * carLength) + (carLength / 2f);
            float halfClear = GetDoorClearHalfWidth();

            if (state == AgentState.WalkingToPlatform || state == AgentState.Waiting) {
                if (smartActive && noticesLed && st.approachingTrain == null) {
                    rethinkTimer--;
                    if (rethinkTimer <= 0) { rethinkTimer = Program.RandomInt(45, 120); ChooseDoor(st, smartActive, carLength); }
                }
            }

            if (balkDelay > 0) { balkDelay--; return; }

            int cx = (int)(Math.Clamp(x, 0, Program.GRID_W * Program.CELL_SIZE - 1) / Program.CELL_SIZE);
            int cy = (int)(Math.Clamp(y, 0, Program.GRID_H * Program.CELL_SIZE - 1) / Program.CELL_SIZE);

            if (state == AgentState.Waiting || state == AgentState.Boarding)
            {
                for (int ix = cx - 1; ix <= cx + 1; ix++) {
                    for (int iy = cy - 1; iy <= cy + 1; iy++) {
                        if (ix < 0 || ix >= Program.GRID_W || iy < 0 || iy >= Program.GRID_H) continue;
                        var cell = grid[ix + iy * Program.GRID_W];
                        for (int i = 0; i < cell.Count; i++) {
                            Agent a = cell[i];
                            if (a != this && a.state == AgentState.AlightingDoor && a.destStationIdx == st.index) {
                                float minDist = radius + a.radius + 6f;
                                float pdx = x - a.x, pdy = y - a.y;
                                if (pdx > -minDist && pdx < minDist && pdy > -minDist && pdy < minDist && (pdx * pdx + pdy * pdy) < (minDist * minDist)) {
                                    x += (pdx > 0 ? 1 : -1) * 1.5f; if (y < a.y + 10) y += 0.5f;
                                }
                            }
                        }
                    }
                }
            }

            if (state == AgentState.AlightingDoor)
            {
                targetX = x; targetY = st.y + 44f;
                int blockers = 0;
                for (int ix = cx - 1; ix <= cx + 1; ix++) {
                    for (int iy = cy - 1; iy <= cy + 1; iy++) {
                        if (ix < 0 || ix >= Program.GRID_W || iy < 0 || iy >= Program.GRID_H) continue;
                        var cell = grid[ix + iy * Program.GRID_W];
                        for (int i = 0; i < cell.Count; i++) {
                            Agent a = cell[i];
                            if (a.stationIdx == st.index && (a.state == AgentState.Waiting || a.state == AgentState.Boarding)) {
                                if (MathF.Abs(a.x - x) < 20 && (a.y - y) > -6 && (a.y - y) < 26) blockers++;
                            }
                        }
                    }
                }

                int carPax = currentCar != null ? currentCar.passengerCount : 0;
                float frictionMult = MathF.Max(0.35f, 1.0f - (blockers * 0.18f));
                float crowdPenalty = MathF.Max(0, carPax - Program.COMFORT_CAPACITY) * 0.015f;
                float stepY = MathF.Max(0.45f, baseSpeed * frictionMult * (1.0f - crowdPenalty));
                
                y += MathF.Min(targetY - y, stepY);
                ClampToStation(st);
                
                if (y >= st.y + 41f) {
                    state = AgentState.AlightingExit; targetX = exitX; targetY = exitY;
                    Car? carRef = currentCar;
                    if (carRef != null) {
                        lock (carRef) {
                            if (carRef.passengers.Contains(this)) {
                                carRef.passengers.Remove(this); carRef.weightKg = MathF.Max(0, carRef.weightKg - mass);
                                carRef.RecordIrAlighting(); carRef.tempAlighted += groupSize;
                                carRef.passengerCount -= groupSize;
                            }
                        }
                        currentCar = null;
                    }
                }
                return;
            }

            if (state == AgentState.AlightingExit) {
                float dxEx = targetX - x, dyEx = targetY - y, distEx = MathF.Sqrt(dxEx * dxEx + dyEx * dyEx);
                if (distEx > baseSpeed) { x += (dxEx / distEx) * baseSpeed; y += (dyEx / distEx) * baseSpeed; }
                ClampToStation(st);
                if (distEx < 12f) state = AgentState.Done;
                return;
            }

            if (state == AgentState.Waiting && docked != null) {
                Car car = docked.cars[targetCar];
                if (car.passengerCount >= Program.CRUSH_CAPACITY) {
                    int bestC = -1; int minP = int.MaxValue;
                    for (int cI = 0; cI < docked.cars.Count; cI++) {
                        int cP = docked.cars[cI].passengerCount;
                        if (cP < Program.CRUSH_CAPACITY && cP < minP) { minP = cP; bestC = cI; }
                    }
                    if (bestC != -1) { balkDelay = Program.RandomInt(15, 45); targetCar = bestC; doorX = st.x + (targetCar * carLength) + (carLength / 2f); }
                    else return;
                }
                state = AgentState.Boarding; color = Program.C_AGENT_BOARD;
            }

            if (state == AgentState.Boarding && docked == null) {
                state = AgentState.Waiting; color = Program.C_AGENT_WAIT;
                targetX = doorX + queueSide * (halfClear + 3f); targetY = st.y + Program.RandomFloat(22f, 62f);
                return;
            }

            bool alightersExiting = false;
            if (state == AgentState.Boarding && docked != null)
            {
                Car car = docked.cars[targetCar];
                if (car.passengerCount >= Program.CRUSH_CAPACITY) {
                    int bestC = -1; float minDist = float.MaxValue;
                    for (int cI = 0; cI < docked.cars.Count; cI++) {
                        if (docked.cars[cI].passengerCount < Program.CRUSH_CAPACITY) {
                            float dX = MathF.Abs((st.x + cI * carLength + carLength / 2f) - x);
                            if (dX < minDist) { minDist = dX; bestC = cI; }
                        }
                    }
                    if (bestC != -1) { balkDelay = Program.RandomInt(20, 60); targetCar = bestC; doorX = st.x + (targetCar * carLength) + (carLength / 2f); }
                    else { state = AgentState.Waiting; color = Program.C_AGENT_WAIT; targetX = doorX + queueSide * (halfClear + 3f); targetY = st.y + Program.RandomFloat(22f, 62f); return; }
                }

                int doorCx = (int)(Math.Clamp(doorX, 0, Program.GRID_W * Program.CELL_SIZE - 1) / Program.CELL_SIZE);
                int doorCy = (int)(Math.Clamp(st.y + 9f, 0, Program.GRID_H * Program.CELL_SIZE - 1) / Program.CELL_SIZE);
                for (int ix = doorCx - 1; ix <= doorCx + 1; ix++) {
                    for (int iy = doorCy - 1; iy <= doorCy + 1; iy++) {
                        if (ix < 0 || ix >= Program.GRID_W || iy < 0 || iy >= Program.GRID_H) continue;
                        var cell = grid[ix + iy * Program.GRID_W];
                        for (int i = 0; i < cell.Count; i++) {
                            Agent a = cell[i];
                            if (a.state == AgentState.AlightingDoor && a.destStationIdx == stationIdx && a.targetCar == targetCar) { alightersExiting = true; break; }
                        }
                        if (alightersExiting) break;
                    }
                    if (alightersExiting) break;
                }

                if (alightersExiting && selflessness > 0.35f) { targetX = doorX + queueSide * (halfClear + 3f); targetY = st.y + 24f; }
                else { targetX = doorX; targetY = st.y + 9f; }
            }

            float dx = targetX - x, dy = targetY - y, distSq = dx * dx + dy * dy;
            if (distSq > baseSpeed * baseSpeed) { float dist = MathF.Sqrt(distSq); x += (dx / dist) * baseSpeed; y += (dy / dist) * baseSpeed; }

            float personalSpace = radius * 2.5f + organisation * 8.5f;
            for (int ix = cx - 1; ix <= cx + 1; ix++) {
                for (int iy = cy - 1; iy <= cy + 1; iy++) {
                    if (ix < 0 || ix >= Program.GRID_W || iy < 0 || iy >= Program.GRID_H) continue;
                    var cell = grid[ix + iy * Program.GRID_W];
                    for (int i = 0; i < cell.Count; i++) {
                        Agent other = cell[i];
                        if (other == this || other.stationIdx != st.index) continue;
                        if (other.state != AgentState.WalkingToPlatform && other.state != AgentState.Waiting && other.state != AgentState.Boarding) continue;
                        
                        float mDist = radius + other.radius + 2f;
                        float odx = x - other.x; 
                        if (odx > -personalSpace && odx < personalSpace) {
                            float ody = y - other.y; 
                            if (ody > -personalSpace && ody < personalSpace) {
                                float odistSq = odx * odx + ody * ody;
                                if (odistSq > 0 && odistSq < mDist * mDist) { 
                                    float odist = MathF.Sqrt(odistSq);
                                    x += (odx / odist) * 0.40f; y += (ody / odist) * 0.40f; 
                                }
                            }
                        }
                    }
                }
            }

            bool isYielding = state == AgentState.WalkingToPlatform || state == AgentState.Waiting || (state == AgentState.Boarding && selflessness > 0.35f && alightersExiting);
            if (isYielding && halfClear > 0.5f && y < st.y + 48f) {
                float offDoor = x - doorX;
                if (MathF.Abs(offDoor) < halfClear) x = doorX + (offDoor == 0 ? queueSide : (offDoor > 0 ? 1 : -1)) * halfClear;
            }

            ClampToStation(st);

            if (state == AgentState.WalkingToPlatform && distSq < 64f) state = AgentState.Waiting;
            else if (state == AgentState.Boarding && docked != null)
            {
                float boardDx = x - doorX, boardDy = y - (st.y + 9f);
                if ((boardDx * boardDx + boardDy * boardDy) < 256f)
                {
                    Car car = docked.cars[targetCar];
                    lock (car) {
                        if (car.passengerCount < Program.CRUSH_CAPACITY && car.doorCooldown <= 0) {
                            state = AgentState.OnTrain;
                            currentCar = car;
                            car.passengers.Add(this); car.passengerCount += groupSize;
                            car.RecordIrBoarding(); car.tempBoarded += groupSize; car.weightKg += mass;
                            float crowdedness = MathF.Max(0, car.passengerCount - Program.COMFORT_CAPACITY) / (float)(Program.CRUSH_CAPACITY - Program.COMFORT_CAPACITY);
                            car.doorCooldown = 2 + (int)(7f * crowdedness);
                        }
                    }
                }
            }
        }
    }

    public class Simulation
    {
        public bool ultraFastMode = true, smartPlatformActive = false;
        public float simMinutes = 6 * 60 + 45;
        
        int carLength, trainLength;
        float loopSpan;
        int trackedTrainIdx = 0;
        Car? selectedCar = null;

        List<Station> stations = new List<Station>();
        List<Train> trains = new List<Train>();
        List<Agent> agents = new List<Agent>();
        Dictionary<string, Slider> sliders = new Dictionary<string, Slider>();
        
        List<HistoryRecord>[][] fleetHistory = new List<HistoryRecord>[Program.NUM_CARS][];
        List<Agent>[] grid = new List<Agent>[Program.GRID_W * Program.GRID_H];

        public List<string> stopLog = new List<string>();
        public List<float> clearanceHistory = new List<float>();
        public List<bool> smartHistory = new List<bool>();
        List<int> activeLedStations = new List<int>();
        float predictionConfidence = 0.0f;
        int totalFinished = 0, stopCounter = 0;

        Camera2D camera = new Camera2D();

        public Simulation()
        {
            sliders["organisation"] = new Slider(525, 26, 135, "Organisation", 0.65f);
            sliders["selflessness"] = new Slider(525, 56, 135, "Selflessness", 0.60f);
            sliders["awareness"] = new Slider(525, 86, 135, "LED Awareness", 0.80f);
            sliders["impaired"] = new Slider(525, 116, 135, "Reduced Mobility", 0.20f);
            
            for (int i = 0; i < grid.Length; i++) grid[i] = new List<Agent>();
            for (int c = 0; c < Program.NUM_CARS; c++) {
                fleetHistory[c] = new List<HistoryRecord>[Program.NUM_STATIONS];
                for (int s = 0; s < Program.NUM_STATIONS; s++) fleetHistory[c][s] = new List<HistoryRecord>();
            }

            camera.Zoom = 1.0f;
            camera.Offset = new Vector2(0, 110);
            
            ResetState();
        }

        public void ResetState()
        {
            stations.Clear(); trains.Clear(); agents.Clear(); stopLog.Clear();
            clearanceHistory.Clear(); smartHistory.Clear(); stopCounter = 0;
            selectedCar = null;

            for (int c = 0; c < Program.NUM_CARS; c++)
                for (int s = 0; s < Program.NUM_STATIONS; s++)
                    fleetHistory[c][s].Clear();

            carLength = 120;
            trainLength = carLength * Program.NUM_CARS;
            int gap = 300;

            string[] eTypes = { "LEFT", "CENTER", "RIGHT" };
            for (int i = 0; i < Program.NUM_STATIONS; i++) {
                string zone = Program.RandomInt(2) == 0 ? "RESIDENTIAL" : "WORK";
                string ent = eTypes[Program.RandomInt(eTypes.Length)];
                stations.Add(new Station(i, gap + i * (trainLength + gap), 302, trainLength, zone, ent));
            }

            loopSpan = (stations[Program.NUM_STATIONS - 1].x + trainLength) - (-trainLength - 800f);

            // Stagger 3 trains evenly along the 14-station corridor
            int[] startStations = { 0, 5, 10 };
            for (int t = 0; t < Program.NUM_TRAINS; t++) {
                int stIdx = startStations[t % Program.NUM_STATIONS];
                float startX = stations[stIdx].x - trainLength - (t == 0 ? 30f : 120f);
                trains.Add(new Train(t, startX, 244, stIdx, carLength, fleetHistory));
            }

            simMinutes = 6 * 60 + 45;
            trackedTrainIdx = 0;
            RefreshPredictiveGuidance();
        }

        public Dictionary<string, float> GetSimParams() => sliders.ToDictionary(s => s.Key, s => s.Value.value);

        public void ComputePredictionConfidence(Train refTrain, int targetStIdx, float queryTimeMin)
        {
            float binTime = MathF.Floor(queryTimeMin / 15f) * 15f;
            List<float> effWeights = new List<float>(), rateSpreads = new List<float>(), fusionErrors = new List<float>();

            for (int i = 0; i < refTrain.cars.Count; i++) {
                var c = refTrain.cars[i];
                var (rate, wSum) = c.PredictAlightRate(targetStIdx, binTime, 120f);
                effWeights.Add(wSum);
                
                var nearRates = new List<float>();
                foreach (var r in c.sharedHistory[targetStIdx]) {
                    if (Program.CircularMinutesDiff(binTime, r.timeMin) <= 120f) nearRates.Add(r.rate);
                }
                if (nearRates.Count >= 2) rateSpreads.Add(nearRates.Max() - nearRates.Min());

                float wPax = c.weightKg / 78f, irPax = MathF.Max(0, c.irCalibratedNet);
                fusionErrors.Add(MathF.Abs(wPax - irPax) / Program.CRUSH_CAPACITY);
            }

            float avgEff = effWeights.Average() / Program.NUM_CARS;
            float sampleScore = MathF.Min(1f, 0.25f + (avgEff / 5.5f) * 0.75f);
            float consistencyScore = rateSpreads.Count > 0 ? MathF.Max(0.40f, 1f - rateSpreads.Average() * 0.75f) : 0.55f;
            float fusionScore = MathF.Max(0.80f, 1f - fusionErrors.Average());

            float conf = sampleScore * (0.65f * consistencyScore + 0.35f * fusionScore);
            predictionConfidence = Math.Clamp((float)Math.Round(conf, 2), 0.15f, 0.99f);
        }

        public void CalculateLedsForStation(Train train, Station st, Station? prevSt = null)
        {
            if (!smartPlatformActive) { for (int i = 0; i < Program.NUM_CARS; i++) st.ledColors[i] = Program.LED_OFF; return; }
            float arrTimeMin = simMinutes + (prevSt != null ? 6f : 2f);

            for (int i = 0; i < Program.NUM_CARS; i++)
            {
                var car = train.cars[i];
                float currentPax = car.GetFusedPassengerEstimate();
                float predictedPax = currentPax;

                if (prevSt != null)
                {
                    float estAlightPrev = 0, estBoardPrev = 0;
                    for (int j = 0; j < agents.Count; j++) {
                        var a = agents[j];
                        if (a.stationIdx == prevSt.index && (a.state == AgentState.WalkingToPlatform || a.state == AgentState.Waiting || a.state == AgentState.Boarding) && a.targetCar == i) estBoardPrev += a.groupSize;
                        if (train.state != TrainState.Arriving && a.state == AgentState.AlightingDoor && a.destStationIdx == prevSt.index && a.targetCar == i) estAlightPrev += a.groupSize;
                    }

                    if (train.state == TrainState.Arriving) {
                        var (prevRate, prevW) = car.PredictAlightRate(prevSt.index, simMinutes + 1f);
                        estAlightPrev = currentPax * (prevW > 0.1f ? prevRate : 0.25f);
                    }
                    predictedPax = Math.Clamp(currentPax - estAlightPrev + estBoardPrev, 0, Program.CRUSH_CAPACITY);
                }

                float loadRatio = predictedPax / Program.COMFORT_CAPACITY;
                var (tgtRate, wSum) = car.PredictAlightRate(st.index, arrTimeMin);
                
                if (wSum >= 0.35f && predictedPax * tgtRate >= (Program.CRUSH_CAPACITY * 0.20f) && loadRatio > 0.40f) st.ledColors[i] = Program.LED_BLUE;
                else if (loadRatio < 0.50f) st.ledColors[i] = Program.LED_GREEN;
                else if (loadRatio < 0.90f) st.ledColors[i] = Program.LED_YELLOW;
                else st.ledColors[i] = Program.LED_RED;
            }
        }

        public void RefreshPredictiveGuidance()
        {
            Train refTrain = trains[trackedTrainIdx];
            if (!smartPlatformActive) { 
                foreach (var s in stations) for (int i = 0; i < Program.NUM_CARS; i++) s.ledColors[i] = Program.LED_OFF;
                activeLedStations.Clear();
                ComputePredictionConfidence(refTrain, refTrain.targetStation, simMinutes);
                return;
            }

            foreach (var s in stations) for (int i = 0; i < Program.NUM_CARS; i++) s.ledColors[i] = Program.LED_OFF;
            var activeSet = new HashSet<int>();

            // Pass 1: Lookahead projections (nextIdx) for Arriving / DoorsOpen trains
            for (int t = 0; t < trains.Count; t++) {
                var tr = trains[t];
                int currIdx = tr.targetStation, nextIdx = (currIdx + 1) % Program.NUM_STATIONS;
                if (tr.state == TrainState.Arriving || tr.state == TrainState.DoorsOpen) {
                    CalculateLedsForStation(tr, stations[nextIdx], stations[currIdx]);
                    activeSet.Add(nextIdx);
                }
            }

            // Pass 2: Immediate incoming projections (currIdx) overwrite if another train is already approaching that station
            for (int t = 0; t < trains.Count; t++) {
                var tr = trains[t];
                int currIdx = tr.targetStation;
                if (tr.state == TrainState.Moving || tr.state == TrainState.Arriving) {
                    CalculateLedsForStation(tr, stations[currIdx], null);
                    activeSet.Add(currIdx);
                }
            }

            activeLedStations = activeSet.OrderBy(x => x).ToList();

            int confSt = refTrain.state == TrainState.Moving ? refTrain.targetStation : (refTrain.targetStation + 1) % Program.NUM_STATIONS;
            float confOffset = refTrain.state == TrainState.Moving ? 2f : 5f;
            ComputePredictionConfidence(refTrain, confSt, simMinutes + confOffset);

            for (int i = 0; i < agents.Count; i++) {
                var a = agents[i];
                if (activeSet.Contains(a.stationIdx) && (a.state == AgentState.WalkingToPlatform || a.state == AgentState.Waiting))
                    a.ChooseDoor(stations[a.stationIdx], smartPlatformActive, carLength);
            }
        }

        public void Update()
        {
            HandleInput();
            int iterations = ultraFastMode ? 600 : 1;
            for (int i = 0; i < iterations; i++)
            {
                simMinutes += 0.08f;
                GenerateAgents();
                UpdateTrains();
                
                for (int g = 0; g < grid.Length; g++) grid[g].Clear();
                for (int s = 0; s < stations.Count; s++) { 
                    var st = stations[s];
                    Array.Clear(st.carQueues, 0, st.carQueues.Length);
                    Array.Clear(st.leftQueues, 0, st.leftQueues.Length);
                    Array.Clear(st.rightQueues, 0, st.rightQueues.Length);
                    st.dockedTrain = null;
                    st.approachingTrain = null;
                    st.isAwake = false;
                }

                for (int t = 0; t < trains.Count; t++) {
                    var tr = trains[t];
                    if (tr.state == TrainState.DoorsOpen) stations[tr.targetStation].dockedTrain = tr;
                    if (tr.state != TrainState.Moving) stations[tr.targetStation].approachingTrain = tr;
                    
                    int prevSt = (tr.targetStation - 1 + Program.NUM_STATIONS) % Program.NUM_STATIONS;
                    int nextSt = (tr.targetStation + 1) % Program.NUM_STATIONS;
                    stations[tr.targetStation].isAwake = true;
                    stations[prevSt].isAwake = true;
                    stations[nextSt].isAwake = true;
                }

                for (int a = 0; a < agents.Count; a++) {
                    var ag = agents[a];
                    if (ag.state == AgentState.Done || ag.state == AgentState.Abandoned || ag.state == AgentState.OnTrain) continue;
                    
                    int cx = (int)(Math.Clamp(ag.x, 0, Program.GRID_W * Program.CELL_SIZE - 1) / Program.CELL_SIZE);
                    int cy = (int)(Math.Clamp(ag.y, 0, Program.GRID_H * Program.CELL_SIZE - 1) / Program.CELL_SIZE);
                    grid[cx + cy * Program.GRID_W].Add(ag);

                    if (ag.state == AgentState.WalkingToPlatform || ag.state == AgentState.Waiting || ag.state == AgentState.Boarding) {
                        if (ag.targetCar >= 0 && ag.targetCar < Program.NUM_CARS) {
                            stations[ag.stationIdx].carQueues[ag.targetCar]++;
                            if (ag.queueSide == -1) stations[ag.stationIdx].leftQueues[ag.targetCar]++;
                            else if (ag.queueSide == 1) stations[ag.stationIdx].rightQueues[ag.targetCar]++;
                        }
                    }
                }

                Parallel.ForEach(agents, a => {
                    a.UpdateAgent(grid, stations, carLength, simMinutes, smartPlatformActive);
                });
                
                totalFinished += agents.RemoveAll(a => a.state == AgentState.Done);
                agents.RemoveAll(a => a.state == AgentState.Abandoned);
            }
        }

        void HandleInput()
        {
            Vector2 mouse = Raylib.GetMousePosition();
            bool mDown = Raylib.IsMouseButtonDown(MouseButton.Left), mPressed = Raylib.IsMouseButtonPressed(MouseButton.Left), mReleased = Raylib.IsMouseButtonReleased(MouseButton.Left);

            if (Raylib.IsKeyPressed(KeyboardKey.F)) ultraFastMode = !ultraFastMode;
            if (Raylib.IsKeyPressed(KeyboardKey.P)) { smartPlatformActive = !smartPlatformActive; RefreshPredictiveGuidance(); }
            if (Raylib.IsKeyPressed(KeyboardKey.R)) ResetState();
            if (Raylib.IsKeyPressed(KeyboardKey.Tab)) { trackedTrainIdx = (trackedTrainIdx + 1) % trains.Count; RefreshPredictiveGuidance(); }
            
            if (Raylib.IsMouseButtonDown(MouseButton.Right)) {
                Vector2 delta = Raylib.GetMouseDelta();
                camera.Target -= delta / camera.Zoom;
            }
            camera.Zoom += Raylib.GetMouseWheelMove() * 0.05f;
            camera.Zoom = Math.Clamp(camera.Zoom, 0.2f, 2.0f);

            if (!ultraFastMode)
            {
                bool sliderChanged = false;
                foreach (var s in sliders.Values) if (s.HandleEvent(mouse, mPressed, mDown, mReleased)) sliderChanged = true;
                if (sliderChanged) { var p = GetSimParams(); foreach (var a in agents) a.SyncCulture(p); RefreshPredictiveGuidance(); }

                if (mPressed && mouse.Y > 110)
                {
                    selectedCar = null;
                    Vector2 worldMouse = Raylib.GetScreenToWorld2D(mouse, camera);
                    for (int t = 0; t < trains.Count; t++) {
                        foreach (var c in trains[t].cars) {
                            if (worldMouse.X >= c.x && worldMouse.X <= c.x + c.length && worldMouse.Y >= c.y && worldMouse.Y <= c.y + Program.CAR_HEIGHT) {
                                selectedCar = c;
                                trackedTrainIdx = t;
                                break;
                            }
                        }
                        if (selectedCar != null) break;
                    }
                }
            }
            
        }

        void GenerateAgents()
        {
            var p = GetSimParams();
            float hour = (simMinutes / 60.0f) % 24.0f;
            bool amPeak = (hour >= 7.0f && hour < 10.0f), pmPeak = (hour >= 16.5f && hour < 19.5f);
            bool isRush = amPeak || pmPeak;

            for (int i = 0; i < stations.Count; i++)
            {
                var st = stations[i];
                if (st.dockedTrain != null) continue;
                bool peaking = (amPeak && st.zoneType == "RESIDENTIAL") || (pmPeak && st.zoneType == "WORK");
                if (Program.RandomFloat(0, 1) < (peaking ? 0.08f : 0.025f))
                {
                    var fwd = new List<Station>();
                    for (int j = 0; j < stations.Count; j++) if (stations[j].index > st.index) fwd.Add(stations[j]);

                    if (fwd.Count > 0)
                    {
                        int dest = fwd[Program.RandomInt(fwd.Count)].index;
                        if (amPeak && st.zoneType == "RESIDENTIAL") { 
                            var w = new List<Station>(); for (int j = 0; j < fwd.Count; j++) if (fwd[j].zoneType == "WORK") w.Add(fwd[j]); 
                            dest = (w.Count > 0 && Program.RandomFloat(0, 1) < 0.82f) ? w[Program.RandomInt(w.Count)].index : dest; 
                        }
                        else if (pmPeak && st.zoneType == "WORK") { 
                            var r = new List<Station>(); for (int j = 0; j < fwd.Count; j++) if (fwd[j].zoneType == "RESIDENTIAL") r.Add(fwd[j]);
                            dest = (r.Count > 0 && Program.RandomFloat(0, 1) < 0.82f) ? r[Program.RandomInt(r.Count)].index : dest; 
                        }
                        
                        Agent a = new Agent(st.entranceX + Program.RandomFloat(-8, 8), st.entranceY, st.index, dest, p, isRush);
                        a.ChooseDoor(st, smartPlatformActive, carLength);
                        agents.Add(a);
                    }
                }
            }
        }

        void UpdateTrains()
        {
            bool anyGuidanceChanged = false;
            float minSafeHeadway = trainLength + 180f;

            for (int t = 0; t < trains.Count; t++)
            {
                Train tr = trains[t];
                Station st = stations[tr.targetStation];
                foreach (var car in tr.cars) if (car.doorCooldown > 0) car.doorCooldown--;

                // Moving-Block Signal Check against train immediately ahead on the line
                float minGapAhead = float.MaxValue;
                for (int o = 0; o < trains.Count; o++) {
                    if (o == t) continue;
                    float gap = trains[o].x - tr.x;
                    if (gap < 0) gap += loopSpan;
                    if (gap < minGapAhead) minGapAhead = gap;
                }
                tr.signalHold = (minGapAhead < minSafeHeadway);

                if (tr.state == TrainState.Moving)
                {
                    if (smartPlatformActive && st.approachingTrain == null) CalculateLedsForStation(tr, st, null);
                    float dist = st.x - tr.x;
                    
                    if (tr.signalHold) {
                        // Hold at red block signal until train ahead clears
                    }
                    else if (dist > 300) {
                        if (tr.tunnelWaitFrames < 90) {
                            tr.tunnelWaitFrames++;
                            if (t == 0) simMinutes += 3.0f / 90.0f;
                        } else tr.x += 16.0f;
                    }
                    else if (dist > 0 && dist <= 180) {
                        tr.tunnelWaitFrames = 0;
                        tr.state = TrainState.Arriving;
                        anyGuidanceChanged = true;
                    }
                    else tr.x += 8.5f;
                }
                else if (tr.state == TrainState.Arriving)
                {
                    float dist = st.x - tr.x;
                    if (dist > 2.0f) {
                        if (!tr.signalHold || dist > 40f) tr.x += MathF.Max(1.1f, dist * 0.045f);
                    }
                    else
                    {
                        tr.x = st.x; tr.state = TrainState.DoorsOpen;
                        tr.currentDwellTicks = 0; tr.lastActiveTick = 0;
                        foreach (var car in tr.cars)
                        {
                            car.arrivingPaxSnapshot = car.passengerCount; car.tempBoarded = 0; car.tempAlighted = 0;
                            float doorX = st.x + (car.index * car.length) + (car.length / 2f);
                            for (int i = car.passengers.Count - 1; i >= 0; i--) {
                                var p = car.passengers[i];
                                if (p.destStationIdx == st.index || st.index == Program.NUM_STATIONS - 1) {
                                    p.state = AgentState.AlightingDoor; p.targetCar = car.index; p.currentCar = car; p.color = Program.C_AGENT_ALIGHT;
                                    p.x = doorX + Program.RandomFloat(-6, 6); p.y = st.y + 8.0f; p.exitX = st.entranceX; p.exitY = st.entranceY;
                                }
                            }
                            car.RecalibrateSensors();
                        }
                        anyGuidanceChanged = true;
                    }
                }
                else if (tr.state == TrainState.DoorsOpen)
                {
                    tr.currentDwellTicks++;
                    if (smartPlatformActive && tr.currentDwellTicks % 10 == 0) {
                        int nextIdx = (tr.targetStation + 1) % Program.NUM_STATIONS;
                        if (stations[nextIdx].approachingTrain == null) CalculateLedsForStation(tr, stations[nextIdx], st);
                    }

                    bool terminus = (st.index == Program.NUM_STATIONS - 1);
                    bool trainHasSpace = false;
                    for (int i = 0; i < tr.cars.Count; i++) if (tr.cars[i].passengerCount < Program.CRUSH_CAPACITY) { trainHasSpace = true; break; }
                    
                    bool alighting = false, boarding = false;
                    for (int i = 0; i < agents.Count; i++) {
                        var a = agents[i];
                        if (a.state == AgentState.AlightingDoor && a.destStationIdx == st.index) alighting = true;
                        if (trainHasSpace && !terminus && a.state == AgentState.Boarding && a.stationIdx == st.index) {
                            Car c = tr.cars[a.targetCar]; 
                            float dx = a.x - (st.x + c.index * c.length + c.length / 2f), dy = a.y - (st.y + 9f);
                            if (dx * dx + dy * dy < 1764f) boarding = true;
                        }
                    }
                    
                    if (terminus) { for (int i = 0; i < tr.cars.Count; i++) if (tr.cars[i].passengers.Count > 0) alighting = true; }
                    if (alighting || boarding) tr.lastActiveTick = tr.currentDwellTicks;

                    if ((!alighting && !boarding && tr.currentDwellTicks >= 65) || tr.currentDwellTicks >= Program.MAX_DWELL_TICKS)
                    {
                        int abandonedThisStop = 0;
                        for (int i = 0; i < agents.Count; i++)
                        {
                            var a = agents[i];
                            if (a.stationIdx == st.index && (a.state == AgentState.Waiting || a.state == AgentState.Boarding || a.state == AgentState.WalkingToPlatform)) {
                                if (a.state == AgentState.Boarding) { a.state = AgentState.Waiting; a.color = Program.C_AGENT_WAIT; a.targetY = st.y + Program.RandomFloat(26f, 62f); }
                                a.trainsMissed++; if (a.trainsMissed >= a.maxMissedTrains) { a.state = AgentState.Abandoned; abandonedThisStop += a.groupSize; }
                            }
                        }

                        float tod = simMinutes % 1440f;
                        for (int i = 0; i < tr.cars.Count; i++) {
                            var c = tr.cars[i];
                            if (c.arrivingPaxSnapshot > 0) {
                                c.sharedHistory[st.index].Add(new HistoryRecord { timeMin = tod, rate = c.tempAlighted / (float)c.arrivingPaxSnapshot, alighted = c.tempAlighted, arrivingPax = c.arrivingPaxSnapshot });
                                if (c.sharedHistory[st.index].Count > 10000) c.sharedHistory[st.index].RemoveAt(0);
                            }
                        }

                        float clearSec = MathF.Max((tr.lastActiveTick / (float)Program.FPS) * Program.DWELL_TIME_SCALE, (65 / (float)Program.FPS) * Program.DWELL_TIME_SCALE);
                        if (tr.currentDwellTicks >= Program.MAX_DWELL_TICKS && (alighting || boarding)) clearSec = Program.MAX_CLEARANCE_SECONDS;
                        st.clearTimes.Add(clearSec);
                        
                        stopCounter++;
                        float hour = (simMinutes / 60.0f) % 24.0f;
                        bool isRush = (hour >= 7.0f && hour < 10.0f) || (hour >= 16.5f && hour < 19.5f);
                        
                        string carLoads = "";
                        for (int i = 0; i < tr.cars.Count; i++) { carLoads += tr.cars[i].passengerCount.ToString(); if (i < tr.cars.Count - 1) carLoads += ","; }
                        
                        stopLog.Add(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2:F1},{3},{4},{5:F1},{6},{7},{8}", stopCounter, st.index, clearSec, smartPlatformActive, isRush, simMinutes, carLoads, totalFinished, abandonedThisStop));
                        clearanceHistory.Add(clearSec); smartHistory.Add(smartPlatformActive);

                        tr.state = TrainState.Moving; tr.targetStation++;
                        if (tr.targetStation >= stations.Count) {
                            tr.targetStation = 0; tr.x = -trainLength - 800; tr.loopsCompleted++;
                            for (int i = 0; i < tr.cars.Count; i++) {
                                foreach (var p in tr.cars[i].passengers) p.currentCar = null;
                                tr.cars[i].passengers.Clear(); tr.cars[i].passengerCount = 0; tr.cars[i].weightKg = 0; tr.cars[i].RecalibrateSensors();
                            }
                        }
                        anyGuidanceChanged = true;
                    }
                }

                for (int i = 0; i < tr.cars.Count; i++) { tr.cars[i].x = tr.x + (i * tr.cars[i].length); tr.cars[i].y = tr.y; }
            }

            if (anyGuidanceChanged) RefreshPredictiveGuidance();
        }


        public void Draw()
{
    Raylib.BeginDrawing();
    Raylib.ClearBackground(new Color(18, 22, 28, 255)); 

    if (ultraFastMode)
    {
        Raylib.DrawText("TIME SKIP ACTIVE", Program.WIDTH / 2 - 200, Program.HEIGHT / 2, 40, Program.LED_BLUE);
        Raylib.DrawText($"Stops Logged: {stopCounter}  |  Press [F] to Return to Real-Time", Program.WIDTH / 2 - 240, Program.HEIGHT / 2 + 50, 20, new Color(150, 160, 175, 255));
        Raylib.EndDrawing();
        return;
    }

    Raylib.BeginMode2D(camera);

    // 1. Draw Sleeker Tracks (Rails and Ballast)
    Raylib.DrawRectangle(-2000, 254, 30000, 44, new Color(12, 15, 20, 255));
    Raylib.DrawRectangle(-2000, 262, 30000, 4, new Color(80, 90, 105, 255));
    Raylib.DrawRectangle(-2000, 286, 30000, 4, new Color(80, 90, 105, 255));

    int halfCorridor = (int)(sliders["organisation"].value * 14f);

    // 2. Draw Stations with Shadows & Rounded Corners
    foreach (var st in stations)
    {
        bool hasLeds = smartPlatformActive && activeLedStations.Contains(st.index);
        float hr = (simMinutes / 60.0f) % 24.0f;
        bool peaking = ((hr >= 7f && hr < 10f) && st.zoneType == "RESIDENTIAL") || ((hr >= 16.5f && hr < 19.5f) && st.zoneType == "WORK");

        Raylib.DrawRectangleRounded(new Rectangle(st.x + 4, st.y + 4, st.width, st.platformH + st.concourseH), 0.05f, 4, new Color(0, 0, 0, 100));
        Raylib.DrawRectangleRounded(new Rectangle(st.x, st.y, st.width, st.platformH + st.concourseH), 0.05f, 4, Program.C_CONCOURSE);
        Raylib.DrawRectangleRounded(new Rectangle(st.x, st.y, st.width, st.platformH), 0.05f, 4, Program.C_PLATFORM);
        Raylib.DrawRectangle((int)st.x, (int)st.y + st.platformH - 4, st.width, 4, new Color(234, 179, 8, 180));

        Color border = hasLeds ? Program.LED_BLUE : (peaking ? new Color(251, 191, 36, 150) : new Color(255, 255, 255, 20));
        Raylib.DrawRectangleLinesEx(new Rectangle(st.x, st.y, st.width, st.platformH + st.concourseH), hasLeds || peaking ? 2 : 1, border);

        for (int i = 0; i < Program.NUM_CARS; i++) {
            int ledWidth = carLength - 8;
            int ledX = (int)st.x + (i * carLength) + 4;
            if (st.ledColors[i].A > 0 && !st.ledColors[i].Equals(Program.LED_OFF)) {
                Raylib.DrawRectangleRounded(new Rectangle(ledX, st.y + 6, ledWidth, 6), 1f, 4, new Color(st.ledColors[i].R, st.ledColors[i].G, st.ledColors[i].B, (byte)100));
            }
            Raylib.DrawRectangleRounded(new Rectangle(ledX, st.y + 6, ledWidth, 4), 1f, 4, st.ledColors[i]);
        }

        string zoneStr = st.index == Program.NUM_STATIONS - 1 ? "TERMINUS" : st.zoneType;
        Color zoneCol = st.zoneType == "RESIDENTIAL" ? new Color(125, 211, 252, 255) : new Color(253, 186, 116, 255);
        Raylib.DrawText($"Station {st.index + 1}  •  {zoneStr}" + (peaking ? " (PEAK)" : ""), (int)st.x + 12, (int)st.y + st.platformH + 12, 10, zoneCol);
        
        string dwell = st.clearTimes.Count > 0 ? $"{st.clearTimes.Last():F1}s" : "--";
        Raylib.DrawText($"Last Dwell: {dwell}", (int)st.x + 12, (int)st.y + st.platformH + 34, 10, new Color(140, 150, 165, 255));
    }

    // 3. Draw Trains
    foreach (var tr in trains)
    {
        string badge = $"TRAIN {tr.index + 1}" + (tr.signalHold ? " [HOLD]" : "");
        Color badgeCol = tr.signalHold ? Program.LED_RED : (tr.index == trackedTrainIdx ? Program.LED_BLUE : new Color(150, 160, 175, 255));
        Raylib.DrawText(badge, (int)tr.x, (int)tr.y - 20, 10, badgeCol);

        foreach (var car in tr.cars)
        {
            Raylib.DrawRectangleRounded(new Rectangle(car.x + 2, car.y + 4, car.length - 4, Program.CAR_HEIGHT), 0.2f, 4, new Color(0, 0, 0, 80));
            Raylib.DrawRectangleRounded(new Rectangle(car.x + 2, car.y, car.length - 4, Program.CAR_HEIGHT), 0.2f, 4, selectedCar == car ? Program.C_TRAIN_SEL : Program.C_TRAIN);
            
            if (selectedCar == car) 
                Raylib.DrawRectangleLinesEx(new Rectangle(car.x + 2, car.y, car.length - 4, Program.CAR_HEIGHT), 2, Program.LED_BLUE);
            
            Raylib.DrawRectangle((int)car.x + 10, (int)car.y + 8, car.length - 20, 12, new Color(30, 35, 45, 255));

            Color doorColor = tr.state == TrainState.DoorsOpen ? Program.C_DOOR_OPEN : new Color(40, 45, 55, 255);
            Raylib.DrawRectangleRounded(new Rectangle(car.x + car.length / 2f - (Program.DOOR_WIDTH / 2f), car.y + Program.CAR_HEIGHT - 6, Program.DOOR_WIDTH, 6), 0.5f, 4, doorColor);
            
            // Fixed readability for passenger counts: Dark font on light gray train!
            string occ = $"{car.passengerCount}";
            int txtW = Raylib.MeasureText(occ, 20);
            Raylib.DrawText(occ, (int)(car.x + car.length / 2f - txtW / 2f), (int)car.y + 16, 20, new Color(20, 25, 35, 255));
        }
    }

    // 4. Draw Agents with Shadows
    foreach (var a in agents)
    {
        if (a.state != AgentState.OnTrain && a.state != AgentState.Done && a.state != AgentState.Abandoned) {
            Raylib.DrawCircle((int)a.x, (int)a.y + 2, a.radius, new Color(0, 0, 0, 70));
            Raylib.DrawCircle((int)a.x, (int)a.y, a.radius, a.color);
            if (a.impaired) Raylib.DrawCircleLines((int)a.x, (int)a.y, a.radius + 1, new Color(255, 255, 255, 200));
        }
    }

    Raylib.EndMode2D();
    
    // ==========================================
    // 5. REDESIGNED UI DASHBOARD (Sleeker Top Bar)
    // ==========================================
    
    Raylib.DrawRectangle(0, 0, Program.WIDTH, 110, new Color(15, 18, 24, 245));
    Raylib.DrawLine(0, 110, Program.WIDTH, 110, new Color(40, 50, 65, 255));

    // Left Block: Title & System Status
    Raylib.DrawText("SMART PLATFORM", 30, 20, 20, new Color(240, 245, 250, 255));
    Raylib.DrawText("AI PREDICTIVE ROUTING", 30, 46, 10, new Color(140, 150, 165, 255));
    
    string sysStatus = smartPlatformActive ? "ACTIVE" : "DISABLED";
    Color sysColor = smartPlatformActive ? Program.LED_GREEN : Program.LED_RED;
    Raylib.DrawRectangleRounded(new Rectangle(30, 64, 80, 24), 0.5f, 4, new Color(sysColor.R, sysColor.G, sysColor.B, (byte)30));
    Raylib.DrawText(sysStatus, 45, 71, 10, sysColor);

    // Middle-Left Block: Clock & Performance
    float hrUI = (simMinutes / 60.0f) % 24.0f;
    string pName = (hrUI >= 7f && hrUI < 10f) ? "AM PEAK" : ((hrUI >= 16.5f && hrUI < 19.5f) ? "PM PEAK" : ((hrUI >= 10f && hrUI < 16.5f) ? "MIDDAY" : "NIGHT"));
    
    Raylib.DrawText($"DAY {(int)(simMinutes/(24*60)) + 1}", 380, 20, 10, new Color(140, 150, 165, 255));
    Raylib.DrawText($"{(int)hrUI:00}:{(int)simMinutes%60:00}", 380, 36, 30, Program.C_UI); // 30 is a base-10 multiple, renders clean
    Raylib.DrawRectangleRounded(new Rectangle(470, 42, 70, 20), 0.5f, 4, new Color(255, 255, 255, 15));
    Raylib.DrawText(pName, 480, 47, 10, new Color(200, 210, 225, 255));

    Train tracked = trains[trackedTrainIdx];
    Raylib.DrawText($"Following: Train {tracked.index + 1} ({tracked.state})  •  Total Stops: {stopCounter}", 380, 75, 10, new Color(140, 150, 165, 255));

    // Middle-Right Block: Sliders 
    int sliderStartX = 770;
    Raylib.DrawRectangleRounded(new Rectangle(sliderStartX - 20, 15, 360, 80), 0.1f, 4, new Color(25, 30, 40, 255));
    
    var sList = new List<Slider>(sliders.Values);
    sList[0].rect = new Rectangle(sliderStartX, 35, 130, 6);
    sList[1].rect = new Rectangle(sliderStartX, 70, 130, 6);
    sList[2].rect = new Rectangle(sliderStartX + 190, 35, 130, 6);
    sList[3].rect = new Rectangle(sliderStartX + 190, 70, 130, 6);
    foreach (var s in sList) s.Draw();

    // Far Right Block: Clean Inspector Panel
    int panelX = 1180;
    Raylib.DrawRectangleRounded(new Rectangle(panelX, 15, Program.WIDTH - panelX - 30, 80), 0.1f, 4, new Color(25, 30, 40, 255));
    
    if (selectedCar != null)
    {
        float fused = selectedCar.GetFusedPassengerEstimate();
        Raylib.DrawText($"CARRIAGE {selectedCar.index} SENSORS (TRAIN {selectedCar.trainIndex + 1})", panelX + 16, 26, 10, new Color(125, 211, 252, 255));
        Raylib.DrawText($"Physical Load: {selectedCar.weightKg:F0}kg   |   Count: {selectedCar.passengerCount} pax   |   Fused Est: {fused:F0} pax", panelX + 16, 44, 20, Program.C_UI);
        Raylib.DrawText($"IR Drift Calibrations: {selectedCar.recalibrationCount}    |    Net IR Delta: {selectedCar.irCalibratedNet}p", panelX + 16, 72, 10, new Color(140, 150, 165, 255));
    }
    else
    {
        Raylib.DrawText("CARRIAGE INSPECTOR", panelX + 16, 26, 10, new Color(140, 150, 165, 255));
        Raylib.DrawText("Select any train carriage to view live sensor telemetry.", panelX + 16, 48, 20, new Color(90, 100, 115, 255));
    }

    // Legend & Controls placed safely at the very bottom of the screen
    Raylib.DrawText("CONTROLS: [P] Toggle AI  •  [F] Skip Time  •  [Tab] Cycle Train  •  [Right-Click] Pan  •  [Scroll] Zoom", 30, Program.HEIGHT - 24, 10, new Color(100, 110, 125, 255));

    Raylib.EndDrawing();
}

        public void ExportCSV()
        {
            if (stopLog.Count > 0)
            {
                using (StreamWriter sw = new StreamWriter("hackathon_sim_results.csv"))
                {
                    sw.WriteLine("stop,station,clear_time,smart,is_rush,time,car_0,car_1,car_2,car_3,car_4,car_5,car_6,car_7,total_throughput,abandoned");
                    foreach (var line in stopLog) sw.WriteLine(line);
                }
            }
        }
    }
}