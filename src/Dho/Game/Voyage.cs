using Dho.Data;

namespace Dho.Game;

internal enum Mode { Port, Sea }

/// <summary>어떤 창이 떠 있는가.</summary>
internal enum Dialog { None, Guild, QuestDetail, Landing, Discovery, Report, Supply, Wreck, Skills, Shipyard, Trade, ShipSwap, Items, ShipParts, Aides, Court, CustomBuild, Outfit, UseSkills, QuickSetup, Strengthen, Bank, Vault, Tavern, ShipInfo, University, Character, ShipyardMenu, SpecialBuild, Jobs, Cargo, Sail, Learn, WorkMethod, Combine, Fitting, Recruit, HullBuild, Equip, Battle, LandBattle, Invest, Farm, TavernMenu, FleetReport, Forge, Honors, Ashore, Exile, Library, FoundList, Delegate, Chart, Nav, TradeGuild, Broker, HullPaint, SeaGuild, Nanban, YardRecipes }

internal enum QuestStage { None, Accepted, Discovered }

/// <summary>
/// 게임의 상태와 규칙 — 항구에 머물기, 바다를 달리기, 의뢰를 받아 끝내기.
/// 자료는 <see cref="GameData"/>(JSON)에서 오고, 그리기는 모른다.
/// </summary>
internal sealed partial class Voyage
{
    public const int SailSteps = 4;

    public GameData Data { get; }
    public WorldMap Map { get; }
    public SeaZones Zones { get; }
    private SettingsData Settings => Data.Settings;

    private readonly Dictionary<int, CityData> _cities;
    private readonly Dictionary<int, LandingData> _landings;
    private readonly Dictionary<int, DiscoveryData> _discoveries;
    private readonly Dictionary<int, string> _seas;

    public Mode Mode { get; private set; } = Mode.Port;
    /// <summary>틀어야 할 효과음의 이름들 — 창이 프레임마다 꺼내 튼다.</summary>
    public Queue<string> Cues { get; } = new();

    private Dialog _dialog = Dialog.None;
    /// <summary>떠 있는 창. 스킬 창을 그냥 열면 가르치는 사람이 없는 것이다(<see cref="LearnFrom"/> 로 열어야 배운다).</summary>
    public Dialog Dialog
    {
        get => _dialog;
        set { _dialog = value; Teacher = -1; }
    }

    /// <summary>스킬을 가르치는 조합 마스터의 갈래 — 0 모험, 1 교역, 2 전투. 없으면 -1.</summary>
    public int Teacher { get; private set; } = -1;

    /// <summary>조합 마스터에게 스킬을 배우러 스킬 창을 연다.</summary>
    public void LearnFrom(int group) => (_dialog, Teacher) = (Dialog.Learn, group);

    public static string TeacherName(int group) => group switch { 0 => "모험가조합", 1 => "상인조합", 2 => "해양조합", _ => "조합" };
    /// <summary>항구에서 시내를 내려다보고 있는가.</summary>
    private bool _townView;

    /// <summary>시내에 있는가. 항구로 나오면 건물 안에서도 나온 것이 된다.</summary>
    public bool TownView
    {
        get => _townView;
        set
        {
            _townView = value || _inlandFrom != null;      // 내륙 도시에는 부두가 없다 — 늘 시내다
            if (!value) (Interior, InteriorName) = (0, "");
        }
    }

    /// <summary>들어가 있는 건물 안의 장면 번호. 0 이면 바깥(시내).</summary>
    public int Interior { get; private set; }
    public string InteriorName { get; private set; } = "";

    /// <summary>지금 걷고 있는 장면 — 건물 안이면 그 방, 아니면 시내.</summary>
    public int WalkScene => TownView && Interior != 0 ? Interior : City.TownScene;

    /// <summary>안에 있는 사람의 이름과, 말을 걸면 열리는 창(없으면 None).</summary>
    public string InteriorHost { get; private set; } = "";
    public Dialog InteriorDialog { get; private set; }

    /// <summary>이름에 그 말이 든 건물의 방 장면 번호와 건물 이름.</summary>
    private (string Name, int Scene)? RoomOf(params string[] words)
    {
        foreach (string room in City.Rooms.Split(", ", StringSplitOptions.RemoveEmptyEntries))
        {
            int at = room.LastIndexOf('=');
            if (at > 0 && words.Any(room[..at].Contains) && int.TryParse(room[(at + 1)..], out int scene)) return (room[..at], scene);
        }
        return null;
    }

    /// <summary>시내 지도의 장소 번호에 맞는 건물 안으로 들어간다. 들어갈 방이 없으면 false.</summary>
    public bool EnterPlace(int place)
    {
        (string[] Words, string Host, Dialog Opens)? kind = place switch
        {
            1 => (["모험가조합"], "조합 마스터", Dialog.Guild),
            2 => (["상인조합"], "상인조합 마스터", Dialog.TradeGuild),
            3 => (["해양조합"], "해양조합 마스터", Dialog.SeaGuild),
            13 => (["주점"], "주점 주인", Dialog.Tavern),
            // 대학은 옥스포드의 강의실뿐이다. 다른 도시의 「학교경비」(29)는 항해자 양성학교 — 대학이 아니다(전에는 여기서 대학 창이 열렸다)
            GatePlace when City.Id == OxfordCity => (["강의실"], "교수", Dialog.University),
            29 => (["양성학교", "학교"], "교관", Dialog.None),
            16 => (["서고"], "학자", Dialog.Library),
            201 => (["교회", "성당"], "신부", Dialog.None),
            202 => (["모스크", "교회", "성당"], "이맘", Dialog.None),
            203 => (["사원", "교회", "성당"], "승려", Dialog.None),
            // 300번대에는 조련사 같은 것도 섞여 있다 — 이름으로 가린다
            >= 301 and < 400 when new[] { "왕궁", "궁전", "집무실", "관저", "저택" }.Any(PlaceName(place).Contains)
                => (["왕궁", "궁전", "집무실", "관저", "원수공저택"], "시종장", Dialog.Court),
            >= 1001 and < 2000 when PlaceName(place).Contains("저택") => ([PlaceName(place)], PlaceName(place).Replace(" 대표 저택", " 대표").Replace(" 제독 저택", " 제독").Replace(" 공작저택", " 공작").Replace(" 저택", "").Replace("저택", ""), Dialog.None),
            _ => null,
        };
        if (kind is not { } k || RoomOf(k.Words) is not { } room) return false;
        (Interior, InteriorName, InteriorHost, InteriorDialog, _interiorPlace) = (room.Scene, room.Name, k.Host, k.Opens, place);
        Say($"{room.Name}에 들어섰다.");
        if (k.Opens == Dialog.University) Cues.Enqueue("University");      // 대학으로 옮겨 가는 소리
        return true;
    }

    private int _interiorPlace;

    /// <summary>창이 없는 방의 사람에게 말을 걸었을 때 — 한마디와, 교회에서는 기도.</summary>
    private void TalkInside()
    {
        switch (_interiorPlace)
        {
            case 29: Say($"{InteriorHost}: 「항해자 양성학교다. 수업은 아직 열지 않았다 — 조합에서 의뢰를 받으며 익히게.」"); break;
            case 16: Say($"{InteriorHost}: 「지도와 기록은 여기 다 있소. 찾는 곳이 있으면 모험가조합의 의뢰부터 받아 오시오.」"); break;
            case 201 or 202 or 203:
                Pray(InteriorHost);
                break;
            default: Say($"{InteriorHost}: 「먼 길 오셨소. 바다 이야기나 들려주시오.」"); break;
        }
    }

    public void EnterGuild()
    {
        if (!EnterPlace(1)) Dialog = Dialog.Guild;
    }

    public void LeaveInterior()
    {
        if (Interior == 0) return;
        Say($"{InteriorName}에서 나왔다.");
        (Interior, InteriorName) = (0, "");
    }

    public string PlayerName { get; private set; } = "";
    public int Money { get; private set; }
    public int AdventureExp { get; private set; }
    public int AdventureFame { get; private set; }

    public CityData City { get; private set; }
    public double ShipX { get; private set; }
    public double ShipY { get; private set; }
    /// <summary>뱃머리 방위. 0 이 북쪽, 시계 방향(라디안).</summary>
    public double Heading { get; private set; }
    public double TargetHeading { get; private set; }
    public int Sail { get; private set; }
    public double Knots { get; private set; }

    public double WindDirection { get; private set; } = 2.2;   // 바람이 불어 가는 쪽
    public double WindKnots { get; private set; } = 9;

    public double SecondsAtSea { get; private set; }

    // 지나온 항로(네비게이션에 그린다) — 바다에서 여덟 칸 갈 때마다 한 점, 오래된 것부터 버린다(간격 · 개수는 지은 값)
    private readonly List<(double X, double Y)> _track = [];
    private const int TrackMost = 6000;
    public IReadOnlyList<(double X, double Y)> Track => _track;
    /// <summary>조선소 일을 할 수 있는가 — 항구이거나, 모드를 켜고 바다 위일 때.</summary>
    public bool YardOpen => Mode == Mode.Port || Mode == Mode.Sea && Data.Settings.ModYardAtSea;
    public void ClearTrack() { _track.Clear(); _turnMarks.Clear(); RouteLoaded = false; _routeGoal = null; }
    /// <summary>지금의 조타 기록이 저장해 둔 항로를 불러온 것인가 — 네비게이션이 점들을 줄로 이어 보인다.</summary>
    public bool RouteLoaded { get; private set; }

    // 조타 기록 — 키를 꺾은 자리와 그때 잡은 침로(사용자, 2026-10-09). 많아야 600개(지은 값), 넘으면 오래된 것부터 버린다
    private readonly List<(double X, double Y, double Heading, int Day)> _turnMarks = [];
    private bool _steerHeld;
    /// <summary>Ctrl 을 누른 채 조타하는가 — 한 번에 꺾는 각이 두 배가 된다(사용자, 2026-10-11: 「5도라면 10도」). 창이 틱마다 넣는다.</summary>
    public bool SteerDouble;
    private double _steerRepeat;
    public IReadOnlyList<(double X, double Y, double Heading, int Day)> TurnMarks => _turnMarks;
    /// <summary>지금 조타 기록을 항로로 저장한다 — 이름은 첫 점의 해역 → 끝 점의 해역(같은 이름이 있으면 번호를 붙인다).</summary>
    public void SaveRoute()
    {
        if (_turnMarks.Count < 2) { Say("조타 기록이 둘은 있어야 항로로 저장한다."); return; }
        string from = SeaNameAt(_turnMarks[0].X, _turnMarks[0].Y), to = SeaNameAt(_turnMarks[^1].X, _turnMarks[^1].Y), name = $"{from} → {to}";
        for (int n = 2; Data.Routes.Exists(r => r.Name == name); n++) name = $"{from} → {to} ({n})";
        Data.Routes.Add(new SavedRoute { Name = name, Saved = $"{DateTime.Now:yyyy-MM-dd HH:mm}", Points = [.. _turnMarks.SelectMany(m => new[] { (int)m.X, (int)m.Y, (int)Math.Round(m.Heading * 180 / Math.PI) })] });
        Data.SaveRoutes();
        Say($"항로 「{name}」을(를) 저장했다. (조타 기록 {_turnMarks.Count}개)");
    }
    /// <summary>저장해 둔 항로를 조타 기록으로 불러온다(지금 기록은 바뀐다).</summary>
    public void LoadRoute(SavedRoute route)
    {
        StopFollow();
        _turnMarks.Clear();
        for (int k = 0; k + 2 < route.Points.Count; k += 3) _turnMarks.Add((route.Points[k], route.Points[k + 1], route.Points[k + 2] * Math.PI / 180, 0));
        // 불러온 항로는 점들을 이은 줄로 보인다(사용자, 2026-10-10) — 전에는 그 항로를 만들 때 지나온 자취를 「지나온 항로」에 덮어 보였다. 이제 지나온 항로는 건드리지 않는다
        RouteLoaded = true;
        _routeGoal = RouteGoal(route);
        Say($"항로 「{route.Name}」을(를) 불러왔다. (조타 기록 {_turnMarks.Count}개)");
    }
    // 불러온 항로의 목적지 도시 — 끝까지 따라가면 거기에 입항한다(사용자, 2026-10-10: 「늘 자동으로 입항」).
    // 항로에 적힌 도시가 없으면(전에 저장한 항로) 지나온 점의 끝 — 없으면 조타 기록의 끝 점 — 이 앞바다(입항할 수 있는 거리)에 드는 항구
    private CityData? _routeGoal;
    private CityData? RouteGoal(SavedRoute route)
    {
        if (route.CityId != 0) return Data.Cities.Find(c => c.Id == route.CityId);
        var end = route.Trail.Count >= 2 ? route.Trail[^2..] : route.Points.Count >= 3 ? route.Points.GetRange(route.Points.Count - 3, 2) : null;
        if (end == null) return null;
        return Data.Cities.Where(c => c.SeaX != 0 || c.SeaY != 0)
            .Select(c => (City: c, Far: Math.Pow(WorldMap.DeltaX(end[0], c.SeaX), 2) + Math.Pow(c.SeaY - end[1], 2)))
            .Where(c => c.Far < Settings.PortRange * Settings.PortRange).OrderBy(c => c.Far).Select(c => c.City).FirstOrDefault();
    }
    /// <summary>항로의 끝 점을 지나 목적지 항구로 들어가는 중이면 그 도시.</summary>
    public CityData? FollowPort => TurnFollow && !TurnFollowBack && TurnFollowAt >= _turnMarks.Count ? _routeGoal : null;
    public void RemoveRoute(SavedRoute route) { Data.Routes.Remove(route); Data.SaveRoutes(); }
    /// <summary>항로를 복제한다 — 같은 점들로 「이름 (복제)」를 그 항로 바로 아래에 넣는다(사용자, 2026-10-10).</summary>
    public SavedRoute CopyRoute(SavedRoute route)
    {
        string name = $"{route.Name} (복제)";
        for (int n = 2; Data.Routes.Exists(r => r.Name == name); n++) name = $"{route.Name} (복제 {n})";
        var copy = new SavedRoute { Name = name, Saved = $"{DateTime.Now:yyyy-MM-dd HH:mm}", Points = [.. route.Points], Trail = [.. route.Trail], CityId = route.CityId };
        Data.Routes.Insert(Math.Max(0, Data.Routes.IndexOf(route)) + 1, copy);
        Data.SaveRoutes();
        Say($"항로 「{route.Name}」을(를) 복제했다 — 「{name}」.");
        return copy;
    }

    // 항로 만들기(사용자, 2026-10-09) — 켜면 그때까지의 조타 기록을 항로로 저장해 두고 새로 적기 시작한다.
    // 도시를 떠나서 도시에 들 때까지가 항로 하나: 입항하면 「떠난 도시 → 든 도시」로 저절로 저장되고(지나온 점과 조타 기록), 다음 출항부터 새 항로가 된다.
    // 켜 둔 것은 게임을 끄면 풀린다(저장에 넣지 않았다)
    public bool RouteMaking { get; private set; }
    private string _routeFrom = "";
    public void MakeRoute()
    {
        if (RouteMaking) { RouteMaking = false; Say("항로 만들기를 껐다."); return; }
        if (_turnMarks.Count >= 2) SaveRoute();      // 기존 것은 자동 저장
        ClearTrack();
        (RouteMaking, _routeFrom) = (true, Mode == Mode.Port ? City.Name : SeaNameAt(ShipX, ShipY));
        Say(Mode == Mode.Port ? $"항로 만들기 — {City.Name}을(를) 떠나 다음 도시에 들 때까지가 항로 하나로 저장된다." : $"항로 만들기 — 여기({_routeFrom})부터 다음 도시에 들 때까지가 항로 하나로 저장된다.");
    }
    // 출항: 새 항로의 처음
    private void RouteMakingDeparts()
    {
        if (!RouteMaking) return;
        ClearTrack();
        _routeFrom = City.Name;
    }
    // 입항: 떠난 곳 → 이 도시로 저장(지나온 점이 둘은 있어야 한다)
    private void RouteMakingArrives(CityData city)
    {
        if (!RouteMaking || _track.Count < 2) return;
        string name = $"{_routeFrom} → {city.Name}";
        for (int n = 2; Data.Routes.Exists(r => r.Name == name); n++) name = $"{_routeFrom} → {city.Name} ({n})";
        Data.Routes.Add(new SavedRoute
        {
            Name = name, Saved = $"{DateTime.Now:yyyy-MM-dd HH:mm}",
            Points = [.. _turnMarks.SelectMany(m => new[] { (int)m.X, (int)m.Y, (int)Math.Round(m.Heading * 180 / Math.PI) })],
            Trail = [.. _track.SelectMany(p => new[] { (int)p.X, (int)p.Y })],
            CityId = city.Id,
        });
        Data.SaveRoutes();
        Say($"항로 「{name}」을(를) 저장했다. (지나온 점 {_track.Count}개 · 조타 기록 {_turnMarks.Count}개)");
    }

    /// <summary>조타 기록 하나의 침로를 고친다 · 지운다(네비게이션의 조타 기록 창).</summary>
    public void SetTurnHeading(int index, double heading) { if (index >= 0 && index < _turnMarks.Count) _turnMarks[index] = _turnMarks[index] with { Heading = Normalize(heading) }; }
    public void RemoveTurn(int index) { if (index >= 0 && index < _turnMarks.Count) _turnMarks.RemoveAt(index); }
    /// <summary>조타 기록의 자리를 옮긴다(침로 · 날짜는 그대로) — 네비게이션에서 항로를 편집할 때.</summary>
    public void MoveTurn(int index, double x, double y) { if (index >= 0 && index < _turnMarks.Count) _turnMarks[index] = _turnMarks[index] with { X = x, Y = y }; }
    /// <summary>조타 기록을 하나 끼워 넣는다 — index 번과 다음 번의 한가운데(침로는 다음 점 쪽), 끝 점 뒤라면 그 침로로 40 만큼 간 자리(지은 값). 넣은 자리의 번호를 돌려준다.</summary>
    public int InsertTurn(int index)
    {
        if (index < 0 || index >= _turnMarks.Count) return -1;
        var from = _turnMarks[index];
        if (index + 1 < _turnMarks.Count)
        {
            var next = _turnMarks[index + 1];
            double dx = WorldMap.DeltaX(from.X, next.X), dy = next.Y - from.Y;
            _turnMarks.Insert(index + 1, (from.X + dx / 2, from.Y + dy / 2, dx == 0 && dy == 0 ? from.Heading : Normalize(Math.Atan2(dx, -dy)), from.Day));
        }
        else _turnMarks.Add((from.X + Math.Sin(from.Heading) * 40, from.Y - Math.Cos(from.Heading) * 40, from.Heading, from.Day));
        return index + 1;
    }
    /// <summary>편집한 조타 기록을 그 항로에 다시 적는다(이름 · 지나온 점은 그대로) — 사용자, 2026-10-09: 「항로 저장된거 열어서 편집 할 수 있게」.</summary>
    public void UpdateRoute(SavedRoute route)
    {
        if (_turnMarks.Count < 2) { Say("조타 기록이 둘은 있어야 항로로 저장한다."); return; }
        route.Points = [.. _turnMarks.SelectMany(m => new[] { (int)m.X, (int)m.Y, (int)Math.Round(m.Heading * 180 / Math.PI) })];
        route.Saved = $"{DateTime.Now:yyyy-MM-dd HH:mm}";
        Data.SaveRoutes();
        Say($"항로 「{route.Name}」을(를) 고쳐 저장했다. (조타 기록 {_turnMarks.Count}개)");
    }
    // 조타 기록을 항로로 — 고른 기록부터 차례로 그 자리들을 지나가고, 자리에 닿으면 거기 적힌 침로를 잡는다(사용자, 2026-10-09).
    // 손으로 키를 잡으면(글쇠 · 더블클릭) 풀린다. 닿았다고 보는 거리(5)는 지은 값
    public bool TurnFollow { get; private set; }
    public int TurnFollowAt { get; private set; }
    /// <summary>거꾸로 따라가는 중인가 — 고른 기록부터 앞 번호 쪽으로(온 길을 되짚는다).</summary>
    public bool TurnFollowBack { get; private set; }
    public void FollowTurns(int from, bool back = false)
    {
        if (Mode != Mode.Sea || from < 0 || from >= _turnMarks.Count) return;
        CancelDelegate("조타 기록을 따라간다");
        (TurnFollow, TurnFollowAt, TurnFollowBack) = (true, from, back);
        // 돛이 전개(다 편 것)가 아니면 다 펴고 간다(사용자, 2026-10-10) — 네비게이션 창이 열린 채 누르므로 ChangeSail(창이 열려 있으면 안 듣는다)을 거치지 않는다
        if (Sail < SailSteps) { Sail = SailSteps; Cues.Enqueue("Sail"); Say("돛을 전개했다."); }
        Say(back ? $"조타 기록 {from + 1}번부터 거꾸로 따라간다. (1번까지)" : $"조타 기록 {from + 1}번부터 따라간다. (기록 {_turnMarks.Count}개)");
    }
    /// <summary>
    /// 저장해 둔 항로를 골라 그대로 따라간다(사용자, 2026-10-10: 「출항 후 항로 선택 해서 자동이동 할 수 있게 해」) — 그 항로를 불러와,
    /// 배에서 가장 가까운 구간의 앞쪽 점부터 끝 점(목적지)까지 차례로 간다.
    /// </summary>
    public void FollowRoute(SavedRoute route)
    {
        if (Mode != Mode.Sea) { Say("바다에 나가야 항로를 따라갈 수 있다."); Cues.Enqueue("Error"); return; }
        LoadRoute(route);
        if (_turnMarks.Count == 0) return;
        // 어디서부터: 가장 가까운 「점」으로 가면 항로 한가운데에서 걸었을 때 지나온 점으로 되돌아간다(사용자, 2026-10-10: 「여기에서 따라가기 했더니 다시 리스본 앞바다로 가네」).
        // 그래서 배에서 가장 가까운 「구간」을 찾아 그 구간의 앞쪽 점부터 간다. 가는 쪽은 짐작하지 않는다 — 항로의 목적지는 끝 점이니 늘 끝 점 쪽으로 간다
        // (사용자: 「가는중인지 오는중인지를 니가 모르나? 목적지는 정해져있는데」; 되짚어 가려면 점을 눌러 「여기부터 거꾸로 따라가기」)
        int start = 0;
        double best = double.MaxValue;
        for (int k = 0; k + 1 < _turnMarks.Count; k++)
        {
            var (a, b) = (_turnMarks[k], _turnMarks[k + 1]);
            // 배를 원점으로 놓고 본 구간(가로는 세계의 가장자리를 넘어 가까운 쪽으로)
            double ax = WorldMap.DeltaX(ShipX, a.X), ay = a.Y - ShipY, bx = ax + WorldMap.DeltaX(a.X, b.X), by = ay + (b.Y - a.Y);
            double sx = bx - ax, sy = by - ay, length = sx * sx + sy * sy;
            double t = length < 1e-9 ? 0 : Math.Clamp(-(ax * sx + ay * sy) / length, 0, 1);
            double px = ax + sx * t, py = ay + sy * t, far = px * px + py * py;
            if (far >= best) continue;
            best = far;
            start = k + 1;
        }
        FollowTurns(start);
    }
    public void StopFollow(string why = "")
    {
        if (!TurnFollow) return;
        TurnFollow = false;
        Say(why == "" ? "조타 기록 따라가기를 멈췄다." : $"조타 기록 따라가기를 멈췄다 — {why}.");
    }
    // 바다에서 선원이 줄면 까닭이 무엇이든(파도 · 바람 · 굶주림 · 병 · 싸움 …) 기록 창에 알린다(사용자, 2026-10-10).
    // 조금씩 줄 때 줄마다 쏟아지지 않게 1.5초 동안 준 것을 모아 한 줄로 적는다. 배를 갈아타 정원에 맞춰 준 것도 함께 잡힌다
    private int _crewNoted = -1;
    private double _crewNotedAt;
    private void CrewNotice()
    {
        int now = (int)Math.Ceiling(Crew);
        if (_crewNoted < 0 || now > _crewNoted) { (_crewNoted, _crewNotedAt) = (now, Clock); return; }
        if (now == _crewNoted || Clock - _crewNotedAt < 1.5) return;
        Say($"선원이 {_crewNoted - now}명 줄었다. (남은 선원 {now}명)");
        (_crewNoted, _crewNotedAt) = (now, Clock);
    }
    // 해역이 바뀌면 기록 창에 알린다(사용자, 2026-10-10). 출항한 첫 해역은 알리지 않는다(출항 글이 이미 있다)
    private string _zoneNoted = "";
    /// <summary>해역 네모를 보일 때까지의 시각(Clock) — 해역에 들어선 뒤 몇 초.</summary>
    public double ZoneCardUntil { get; private set; }
    private void ZoneNotice()
    {
        string zone = SeaName;
        if (zone == _zoneNoted || zone == "") return;
        if (_zoneNoted != "") Say($"해역이 바뀌었다 — {zone}.");
        _zoneNoted = zone;
        ZoneCardUntil = Clock + 6;      // 화면 위쪽 가운데에 해역 이름 네모가 잠깐 뜬다(출항한 첫 해역에서도)
    }
    private void TickFollow()
    {
        if (!TurnFollow) return;
        // 끝 점을 지났고 목적지 항구가 있으면 그 항구 자리로 더 가서, 앞바다에 들면 입항한다
        var port = FollowPort;
        // 목적지 앞바다에 들었으면 남은 점이 있어도 바로 입항한다 — 「입항한다」가 떴는데도 남은 점(물가 가까이 찍힌 끝 점)을 마저 밟으려고
        // 뱃머리를 돌리다 좌초했다(사용자, 2026-10-11)
        if (port == null && !TurnFollowBack && _routeGoal is { } goal && PortInReach() == goal) port = goal;
        if (port != null && PortInReach() == port)
        {
            TurnFollow = false;
            EnterPort();
            if (Mode == Mode.Sea && Sail > 0) { Sail = 0; Say("돛을 내렸다."); }      // 입항하지 못했다(허가 · 교전) — 까닭은 EnterPort 가 알렸다
            return;
        }
        if (port == null && (TurnFollowAt < 0 || TurnFollowAt >= _turnMarks.Count)) { StopFollow("끝까지 왔다"); return; }
        var next = port != null ? (X: (double)port.SeaX, Y: (double)port.SeaY, Heading: 0.0, Day: 0) : _turnMarks[TurnFollowAt];
        double dx = WorldMap.DeltaX(ShipX, next.X), dy = next.Y - ShipY;
        if (port == null && Math.Abs(dx) + Math.Abs(dy) < 5)
        {
            // 앞으로 갈 때는 그 자리에 적힌 침로를 잡는다. 거꾸로 갈 때 적힌 침로는 온 쪽의 것이라 쓰지 않고, 다음 기록 쪽을 보게 둔다
            if (!TurnFollowBack) TargetHeading = next.Heading;
            TurnFollowAt += TurnFollowBack ? -1 : 1;
            if (FollowPort != null) Say($"항로의 끝 점 — {_routeGoal!.Name}에 입항한다.");
            else if (TurnFollowAt < 0 || TurnFollowAt >= _turnMarks.Count)
            {
                // 끝 점에 닿으면 돛을 내린다 — 그대로 두면 마지막 침로로 계속 가다 뭍에 걸렸다(지은 처리)
                StopFollow("끝까지 왔다");
                if (Sail > 0) { Sail = 0; Say("돛을 내렸다."); }
            }
            return;
        }
        // 바람 · 해류에 밀려 다음 점으로 가는 곧은 길이 땅에 걸리면(사용자, 2026-10-10) 항로 줄로 먼저 돌아간다:
        // 앞 점 → 다음 점의 줄 위에서, 배에서 땅에 안 걸리고 보이는 가장 앞쪽 자리를 겨눈다(지은 셈). 셈이 무거워 0.4초에 한 번만 다시 잡는다
        if (Clock - _followAimAt > 0.4 || _followAimFor != TurnFollowAt)
        {
            (_followAimAt, _followAimFor, _followAim) = (Clock, TurnFollowAt, null);
            _followAimShip = (ShipX, ShipY);
            int before = TurnFollowAt + (TurnFollowBack ? 1 : -1);
            if (before >= 0 && before < _turnMarks.Count && !SeaBetween(ShipX, ShipY, dx, dy))
            {
                var prev = _turnMarks[before];
                double lx = WorldMap.DeltaX(prev.X, next.X), ly = next.Y - prev.Y;
                for (int k = 15; k >= 0; k--)
                {
                    double ax = WorldMap.DeltaX(ShipX, prev.X) + lx * k / 16, ay = prev.Y + ly * k / 16 - ShipY;
                    if (!SeaBetween(ShipX, ShipY, ax, ay)) continue;
                    _followAim = (ax, ay);
                    break;
                }
            }
        }
        if (_followAim is { } aim && Math.Abs(aim.X) + Math.Abs(aim.Y) > 3) (dx, dy) = (aim.X - WorldMap.DeltaX(_followAimShip.X, ShipX), aim.Y - (ShipY - _followAimShip.Y));
        // 바로 앞이 땅이면 비켜 간다 — 가려는 쪽에서 좌우로 10도씩 벌려 가며 앞 30 이 바다인 첫 쪽으로(항로 줄 자체가 곶 · 물목에 스칠 때; 지은 셈)
        double want = Math.Atan2(dx, -dy), reach = Math.Min(30, Math.Sqrt(dx * dx + dy * dy));
        if (Clock - _followDodgeAt > 0.2)
        {
            (_followDodgeAt, _followDodge) = (Clock, 0);
            for (int k = 0; k <= 18; k++)
            {
                double turn = (k + 1) / 2 * (k % 2 == 0 ? 1 : -1) * Math.PI / 18, way = want + turn;
                if (!SeaBetween(ShipX, ShipY, Math.Sin(way) * reach, -Math.Cos(way) * reach)) continue;
                _followDodge = turn;
                break;
            }
        }
        TargetHeading = Normalize(want + _followDodge);
        if (Environment.GetEnvironmentVariable("DHO_FOLLOW") != null && Clock - _followSaidAt > 3 && (_followSaidAt = Clock) > 0) Say($"(시험) 배 {ShipX:0.0},{ShipY:0.0} 침로 {Heading * 180 / Math.PI:0} 겨눔 {want * 180 / Math.PI:0} 비킴 {_followDodge * 180 / Math.PI:0} 속도 {Knots:0.0} 돛 {Sail} 해류 {_currentX:0.00},{_currentY:0.00} 제자리땅 {Map.IsLand(ShipX, ShipY)} 앞3땅 {Map.IsLand(ShipX + Math.Sin(Heading) * 3, ShipY - Math.Cos(Heading) * 3)} 앞길 {SeaBetween(ShipX, ShipY, Math.Sin(Heading) * 30, -Math.Cos(Heading) * 30)} 돛단 {SailSteps}");
    }
    private double _followDodgeAt = double.MinValue, _followDodge, _followSaidAt;
    private double _followAimAt = double.MinValue;
    private int _followAimFor = -1;
    private (double X, double Y)? _followAim;
    private (double X, double Y) _followAimShip;
    /// <summary>(x, y)에서 (dx, dy)만큼 곧게 가는 길이 모두 바다인가 — 0.5 마다 한 번씩 본다(성기게 보면 뭍 칸의 모서리를 건너뛴다).</summary>
    private bool SeaBetween(double x, double y, double dx, double dy)
    {
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1e-6) return !Map.IsLand(x, y);
        // 배 바로 앞 4 는 0.1 마다 — 뭍 칸의 모서리를 0.4 쯤 스치는 것도 잡아야 한다(틱마다 0.04 씩 가다 거기 걸려 섰다). 그 뒤는 0.5 마다
        for (double t = 0.1; t <= length; t += t < 4 ? 0.1 : 0.5)
            if (Map.IsLand(WorldMap.WrapX(x + dx * t / length), y + dy * t / length)) return false;
        return !Map.IsLand(WorldMap.WrapX(x + dx), y + dy);
    }
    private void MarkTurn()
    {
        if (TurnFollow) return;      // 따라가는 동안에는 새로 적지 않는다
        MarkTurnNow();
    }
    private void MarkTurnNow()
    {
        if (Mode != Mode.Sea) return;
        // 같은 자리에서 잇달아 꺾은 것은 마지막 것만 남긴다
        if (_turnMarks.Count > 0 && Math.Abs(WorldMap.DeltaX(_turnMarks[^1].X, ShipX)) + Math.Abs(ShipY - _turnMarks[^1].Y) < 3) _turnMarks.RemoveAt(_turnMarks.Count - 1);
        if (_turnMarks.Count >= 600) _turnMarks.RemoveRange(0, 60);
        _turnMarks.Add((ShipX, ShipY, TargetHeading, DaysAtSea));
    }
    private void MarkTrack()
    {
        if (_track.Count > 0 && Math.Abs(WorldMap.DeltaX(_track[^1].X, ShipX)) + Math.Abs(ShipY - _track[^1].Y) < 8) return;
        if (_track.Count >= TrackMost) _track.RemoveRange(0, TrackMost / 10);
        _track.Add((ShipX, ShipY));
    }
    public int DaysAtSea => (int)(SecondsAtSea / Settings.SecondsPerDay);
    /// <summary>하늘의 때. 0 = 자정, 0.5 = 한낮.</summary>
    public double SkyPhase { get; private set; }
    public double Clock { get; private set; }

    /// <summary>받아 둔 의뢰. 한 번에 하나.</summary>
    public QuestData? Quest { get; private set; }
    public QuestStage QuestStage { get; private set; }
    /// <summary>받은 모험 의뢰(또는 지도)를 포기한다 — 받은 선급금은 돌려준다(가진 만큼; 지은 처리).</summary>
    public void AbandonQuest()
    {
        if (Quest is not { } dropped) return;
        int back = (int)Math.Min(Money, dropped.Advance);
        Money -= back;
        Say($"의뢰 「{dropped.Title}」을(를) 포기했다." + (back > 0 ? $" 선급금 {back:N0} 두캇을 돌려주었다." : ""));
        (Quest, QuestStage) = (null, QuestStage.None);
    }
    /// <summary>조합 창에서 고른 의뢰(아직 받기 전).</summary>
    public QuestData? Offered { get; set; }
    private readonly HashSet<int> _done = [];

    public List<string> Log { get; } = [];

    /// <param name="developer">true 면 캐릭터 만들기와 이어 하기를 건너뛰고 설정의 값으로 바로 시작한다(확인용 대본).</param>
    /// <param name="scratch">이어 하기를 읽지도 적지도 않는다 — 확인용 대본으로 돌릴 때. 사람이 하던 것을 건드리지 않게.</param>
    public Voyage(GameData data, bool developer = false, bool scratch = false)
    {
        _scratch = scratch;
        Data = data;
        foreach (var detail in data.ShipDetails) if (detail.Days > 0) RealBuildDays[detail.Name] = detail.Days;
        Map = new WorldMap();
        Zones = new SeaZones();
        _cities = data.Cities.ToDictionary(c => c.Id);
        // 찍어 둔 자리가 없는 상륙지는 표식(뭍 위에 있다) 둘레의 바다 칸 가운데서 고른다 — 표식에 가깝고, 그 상륙지가 딸린 도시 쪽에 있는 칸을.
        // 표식은 섬 하나만큼 어긋나기도 해서, 가장 가까운 바다만 찾으면 섬의 엉뚱한 쪽에 서곤 한다(「더블린 북쪽」이 아일랜드 서쪽에)
        foreach (var landing in data.Landings.Where(l => l.X == 0 && l.Y == 0 && (l.MapX != 0 || l.MapY != 0)))
        {
            var town = data.Cities.Find(c => c.Id == landing.City && (c.SeaX != 0 || c.SeaY != 0));
            (double Cost, int X, int Y)? best = null;
            for (int ring = 0; ring <= 60; ring++)
                for (int k = 0; k < Math.Max(1, ring * 8); k++)
                {
                    double angle = k * Math.Tau / Math.Max(1, ring * 8);
                    double x = WorldMap.WrapX(landing.MapX + Math.Sin(angle) * ring * 4), y = landing.MapY - Math.Cos(angle) * ring * 4;
                    // 배가 설 수 있게 둘레까지 바다인 칸
                    if (Map.IsLand(x, y) || Map.IsLand(x + 4, y) || Map.IsLand(x - 4, y) || Map.IsLand(x, y + 4) || Map.IsLand(x, y - 4)) continue;
                    // 표식에서 먼 만큼 0.4, 딸린 도시에서 먼 만큼 1 — 표식 둘레 240 안에서 도시 쪽 기슭으로 끌린다(무게는 지은 값)
                    double fromTown = town == null ? 0 : Math.Sqrt(Math.Pow(WorldMap.DeltaX(x, town.SeaX), 2) + Math.Pow(town.SeaY - y, 2));
                    if (town != null && fromTown < 40) continue;      // 항구 바로 앞은 뺀다 — 입항 자리와 겹친다
                    double cost = town == null ? ring * 4 : ring * 4 * 0.4 + fromTown;
                    if (best is not { } b || cost < b.Cost) best = (cost, (int)x, (int)y);
                }
            if (best is { } found) (landing.X, landing.Y, landing.FromMap) = (found.X, found.Y, true);
        }
        _landings = data.Landings.ToDictionary(l => l.Id);
        _discoveries = data.Discoveries.ToDictionary(d => d.Id);
        _seas = data.Seas.ToDictionary(s => s.Id, s => s.Name);

        SkyPhase = Settings.StartSkyPhase;
        City = _cities.TryGetValue(Settings.StartCity, out var start) ? start : data.Cities[0];
        Begin(developer);
    }

    /// <summary>지금 있는 곳의 배경음 번호 — 항구·시내는 도시의 것, 바다는 해역의 것.</summary>
    public int MusicNumber => Mode == Mode.Sea
        ? Data.Seas.Find(s => s.Id == Zones.ZoneAt(ShipX, ShipY))?.Music ?? 0
        : City.Music;

    public string SeaName => _seas.TryGetValue(Zones.ZoneAt(ShipX, ShipY), out var name) ? name : "먼 바다";

    public DiscoveryData? QuestDiscovery => Quest != null && _discoveries.TryGetValue(Quest.DiscoveryId, out var d) ? d : null;
    public LandingData? QuestLanding => Quest != null && _landings.TryGetValue(Quest.LandingId, out var l) ? l : null;
    public string DiscoveryKind(int kind) => Data.DiscoveryKinds.Find(k => k.Id == kind)?.Name ?? "발견물";

    /// <summary>발견물의 랭크와 난이도 글 — 「★★★ 난이도 7」. 별은 gvdb 의 랭크(1 ~ 5), 난이도는 클라이언트 표의 값(전에는 이것을 별로 그렸다). 랭크를 모르면 난이도만.</summary>
    public string DiscoveryStars(DiscoveryData found) =>
        (Data.DiscoveryRanks.TryGetValue(found.Id, out int rank) ? new string('★', rank) + " " : "") + $"난이도 {found.Stars}";
    /// <summary>도시가 어떤 곳인가 — 나라와 소속 갈래, 교역소가 파는 것.</summary>
    public string CityFacts(CityData city)
    {
        string nation = Data.Nations.Find(n => n.Id == city.Nation)?.Name ?? "";
        string kind = city.Kind switch { 0 => "본거지", 1 => "영지", 2 => "동맹항", _ => "" };
        string head = string.Join(" ", new[] { nation, kind }.Where(t => t != ""));
        string goods = string.Join(" · ", (Data.Markets.Find(m => m.CityId == city.Id)?.GoodIds() ?? []).Select(Good).OfType<GoodData>().Select(g => g.Name));
        return (head == "" ? "" : head + "\n") + (goods == "" ? "" : "특산: " + goods);
    }

    /// <summary>
    /// 이 도시에 조선소가 있는가(교역 탭의 Shipyard). 시내 지도에 조선소 표식이 없어도 gvdb 에 그 도시 조선소가 파는 배가 적혀 있으면 있다 —
    /// 천주가 그렇다(사용자, 2026-10-10: 「천주 왔는데 조선소가 없는데」) — 그때는 조선소 창만 연다.
    /// </summary>
    public bool HasShipyard => Data.Shipyards.ContainsKey(City.Id) || LocalRecipes().Count > 0 || (TownMap is { Marks.Count: > 0 } map
        ? map.Marks.Any(m => m.Place is 9 or 30)
        : Data.Markets.Find(m => m.CityId == City.Id)?.Shipyard ?? true);

    private (int City, TownMap? Map) _townMap;

    /// <summary>이 도시의 원본 시내 지도(그림과 시설 자리). 없으면 null.</summary>
    public TownMap? TownMap
    {
        get
        {
            if (_townMap.City != City.Id) _townMap = (City.Id, Dho.Data.TownMap.Load(City.Id));
            return _townMap.Map;
        }
    }

    /// <summary>소지품 창을 도구점 쪽지로 열라는 표시(창이 보고 끈다).</summary>
    public bool ItemShopOpen { get; set; }

    /// <summary>시설 앞에 서 있는 사람의 이름(없는 시설이면 null) — 표 98 의 NPC 갈래 이름을 따른다.</summary>
    public static string? KeeperName(int place) => place switch
    {
        20 or 401 => "도시관리",           // 투자를 받는다(본거지에서는 왕궁의 귀족이 받는다)
        4 or 5 => "항구관리",              // 도시마다 항구 앞에 선다(사용자, 2026-10-07) — 말을 걸면 부두로(출항 · 보급)
        9 or 30 => "조선소 주인",
        14 or 21 or 22 or 25 => "은행원",
        12 => "대장장이",
        10 or 32 => "교역소 주인",
        11 or 31 => "도구점 주인",
        13 => "주점 주인",
        _ => null,
    };

    /// <summary>
    /// 이 도시에서 그 장소 앞에 서는 사람 — 내륙 도시(옥스포드)에서는 「항구」 표식이 마차 타는 곳이라 마부가 서고, 옥스포드의 문지기(17) 앞에도 사람이 선다
    /// (말을 걸면 강의실 — 사람이 없어 들어갈 길이 안 보였다: 사용자, 2026-10-11 「마차로 왔는데 npc가 안보이는데」). 런던의 마차 표식에도 마부가 선다.
    /// </summary>
    public string? KeeperNameHere(int place) =>
        Inland && place is 4 or 5 ? "마부"
        : place == CarriagePlace && City.Id == LondonCity ? "마부"
        : place == GatePlace && City.Id == OxfordCity ? "문지기"
        : KeeperName(place);

    /// <summary>개발 메뉴: 돈을 늘리거나 줄인다.</summary>
    public void AddMoney(int amount)
    {
        Money = Math.Max(0, Money + amount);
        Say($"(개발) 소지금 {(amount >= 0 ? "+" : "")}{amount:N0} → {Money:N0} 두캇");
    }

    /// <summary>건물 안의 사람과 출구에 붙이는 가짜 장소 번호.</summary>
    public const int InsideMaster = 9001, InsideExit = 9002, InsideMaid = 9003, InsideSailor = 9004;
    /// <summary>의뢰 중개인 — 항구 앞에 서서 조합의 의뢰를 이어 준다(사용자, 2026-10-08: 「항구 앞에 의뢰 중계인을 둬」). 원본에서도 조합이 없는 도시는 중개인이 의뢰를 낸다(gvdb 도시 쪽의 「仲介人」).</summary>
    public const int Broker = 9005;
    /// <summary>주점에 여급이 있는 도시 — 원본은 도시마다 다른 여급이 있고 없는 곳도 있다. 어느 도시인지 자료가 없어 본거지에만 둔다.</summary>
    public bool HasMaid => City.Kind == 0;

    public string PlaceName(int place) => place == Broker ? "의뢰 중개인" : place == InsideMaster ? InteriorHost : place == InsideMaid ? "여급" : place == InsideSailor ? "뱃사람" : place == InsideExit ? "출구" : Data.Places.Find(p => p.Id == place)?.Name ?? (place > 1000 ? "저택" : $"장소 {place}");

    /// <summary>시내에서 그 시설에 닿았을 때 — 하는 일이 있는 곳이면 창을 연다.</summary>
    /// <summary>시내 사람이 방금 한 말 — 머리 위 말풍선으로 몇 초 보인다(원본 화면처럼; 사용자, 2026-10-10). 기록에도 「이름 : 말」로 남는다.</summary>
    public (string Who, string Words, double Until)? Speech { get; private set; }
    public void Speak(string who, string words)
    {
        Speech = (who, words, Clock + 6);
        Say($"{who} : {words}");
    }

    /// <summary>시설 사람의 인사말 — 말을 걸면 머리 위 말풍선으로 뜬다. 모두 제 글이다(원본 글을 옮기지 않는다).</summary>
    private static string Greeting(int place) => place switch
    {
        1 => "어서 오게. 새 의뢰가 들어와 있네.",
        3 => "바다가 시끄럽네. 손을 빌려주겠나?",
        9 or 30 => "배를 보러 왔소? 천천히 둘러보시오.",
        10 or 19 or 26 or 27 or 32 => "어서 오시오. 오늘 시세가 괜찮소.",
        14 or 21 or 22 or 25 => "맡기실 건가요, 찾으실 건가요?",
        11 or 31 => "필요한 물건이 있으면 말씀하시오.",
        12 => "쇠는 달궈져 있소. 무엇을 벼릴까?",
        13 => "어서 오시오! 한잔하고 가시오.",
        20 or 401 => "이 도시에 힘을 보태 주시겠소?",
        _ => "",
    };

    // ── 내륙 도시 옥스포드: 런던 시내의 「마차」(장소 2501)를 타고 간다 — 원본처럼 런던에서만 갈 수 있다(사용자, 2026-10-11).
    // 배는 런던에 매어 둔 채다. 옥스포드의 「문지기」(장소 17)를 지나면 강의실이고 거기 교수가 대학 창을 연다. 돌아올 때는 옥스포드의 「항구」 표식(마차 타는 곳).
    // 마차 삯 · 걸리는 날은 자료가 없어 두지 않았다(바로 닿는다 — 줄인 것)
    public const int LondonCity = 6, OxfordCity = 186, CarriagePlace = 2501, GatePlace = 17;
    private CityData? _inlandFrom;

    /// <summary>배 없이 마차로 온 내륙 도시에 있는가 — 여기서는 출항할 수 없다.</summary>
    public bool Inland => _inlandFrom != null;

    private void GoInland(CityData to)
    {
        (_inlandFrom, City) = (City, to);
        (Interior, InteriorName, Dialog) = (0, "", Dialog.None);
        TownView = true;
        Say($"마차를 타고 {to.Name}에 닿았다.");
    }

    private void LeaveInland()
    {
        if (_inlandFrom is not { } back) return;
        (City, _inlandFrom) = (back, null);
        (Interior, InteriorName, Dialog) = (0, "", Dialog.None);
        TownView = true;
        Say($"마차를 타고 {back.Name}에 돌아왔다.");
    }

    public void Visit(TownMark mark, string? who = null)
    {
        string name = PlaceName(mark.Place);
        if (mark.Place is not (InsideMaster or InsideMaid or InsideSailor)) Say($"{name}에 왔다.");
        if (who != null && Greeting(mark.Place) is { Length: > 0 } hello) Speak(who, hello);
        if (mark.Place == InsideMaster)
        {
            if (InteriorDialog == Dialog.None) TalkInside();
            else Dialog = InteriorDialog;
            return;
        }
        if (mark.Place == InsideExit) { LeaveInterior(); return; }
        if (mark.Place == Broker) { Speak(name, "일거리를 찾으시오?"); Dialog = Dialog.Broker; return; }      // 말은 제 글(원본 글을 옮기지 않는다)
        if (mark.Place == InsideSailor) { Dialog = Dialog.Recruit; return; }
        if (mark.Place == InsideMaid) { Speak(name, "어서 오세요! 오늘은 무엇을 드릴까요?"); return; }
        if (mark.Place == CarriagePlace && City.Id == LondonCity && _cities.TryGetValue(OxfordCity, out var oxford)) GoInland(oxford);
        else if (mark.Place == 4 && _inlandFrom != null) LeaveInland();      // 내륙 도시의 「항구」 표식은 마차 타는 곳이다 — 떠나온 도시로 돌아간다
        else if (mark.Place is 4 or 5) TownView = false;                     // 항구 · 항구(항구 앞) → 부두로
        else if (mark.Place is 9 or 30) Dialog = Dialog.ShipyardMenu;
        else if (mark.Place is 10 or 19 or 26 or 27 or 32) Dialog = Dialog.Trade;
        else if (mark.Place is 14 or 21 or 22 or 25) Dialog = Dialog.Bank;
        else if (mark.Place is 20 or 401) Dialog = Dialog.Invest;      // 도시관리 — 투자
        else if (mark.Place == 1) EnterGuild();
        else if (mark.Place is 11 or 31 or 12) { ItemShopOpen = true; Dialog = Dialog.Items; }       // 12 대장간 — 돛 도료를 판다
        else if (mark.Place == 13) { if (!EnterPlace(13)) Dialog = Dialog.Tavern; }
        else if (mark.Place == 3) { if (!EnterPlace(3)) Dialog = Dialog.SeaGuild; }      // 해양조합 — 방이 없는 도시는 창을 바로 연다
        else EnterPlace(mark.Place);
    }

    /// <summary>은행에 맡긴 돈 — 난파해도 남는다. 이자는 없다(원본도 없다).</summary>
    public long Savings { get; private set; }

    /// <summary>은행에 맡긴다(양수) · 찾는다(음수). 가진 만큼만.</summary>
    public void Bank(long amount)
    {
        if (amount > 0)
        {
            int put = (int)Math.Min(amount, Money);
            if (put <= 0) return;
            (Money, Savings) = (Money - put, Savings + put);
            Say($"은행에 {put:N0} 두캇을 맡겼다. (예금 {Savings:N0})");
            Cues.Enqueue("Bank");
        }
        else
        {
            int take = (int)Math.Min(Math.Min(-amount, Savings), int.MaxValue - Money);
            if (take <= 0) return;
            (Money, Savings) = (Money + take, Savings - take);
            Say($"은행에서 {take:N0} 두캇을 찾았다. (예금 {Savings:N0})");
        }
    }

    /// <summary>은행 보관함 — 아이템을 맡겨 둔다. 난파해도 남는다.</summary>
    public Dictionary<int, int> Vault { get; } = new();
    public const int VaultSlots = 50;

    /// <summary>보관함에 넣는다(양수) · 꺼낸다(음수).</summary>
    public void Stash(int item, int count)
    {
        var (from, to) = count > 0 ? (Items, Vault) : (Vault, Items);
        int move = Math.Min(Math.Abs(count), from.GetValueOrDefault(item));
        if (move <= 0) return;
        if (count > 0 && !Vault.ContainsKey(item) && Vault.Count >= VaultSlots) { Say("보관함이 가득 찼다."); return; }
        if ((from[item] -= move) <= 0) from.Remove(item);
        to[item] = to.GetValueOrDefault(item) + move;
        Say(count > 0 ? $"{ItemName(item)} {move}개를 보관함에 맡겼다." : $"{ItemName(item)} {move}개를 보관함에서 꺼냈다.");
    }

    /// <summary>모집할 수 있는 선원의 갈래와 한 사람 값 — 이름과 값은 원본 화면의 것이다. 갈래에 따른 차이(숙련도)는 이 게임에 없다.</summary>
    public static readonly (string Name, int Price)[] Recruits = [("신참선원", 50), ("중견선원", 200), ("숙련선원", 1000)];

    /// <summary>주점의 뱃사람에게서 선원을 모집한다 — 갈래마다의 수.</summary>
    public void Recruit(int[] counts)
    {
        int room = (int)Math.Floor(Stats.MaxCrew - Crew), hired = 0, cost = 0;
        for (int kind = 0; kind < Recruits.Length && kind < counts.Length; kind++)
        {
            int take = Math.Min(counts[kind], room - hired);
            (hired, cost) = (hired + take, cost + take * Recruits[kind].Price);
        }
        if (Mode != Mode.Port || hired <= 0 || Money < cost) return;
        Money -= cost;
        Crew += hired;
        Say($"선원 {hired}명을 모집했다. ({cost:N0} 두캇, 선원 {Crew:0}명)");
    }

    /// <summary>선원을 내보낸다 — 필요 선원 밑으로는 못 줄인다. 돈은 돌려받지 않는다.</summary>
    public void DismissCrew(int count)
    {
        int gone = (int)Math.Min(count, Math.Floor(Crew - Stats.MinCrew));
        if (Mode != Mode.Port || gone <= 0) return;
        Crew -= gone;
        Say($"선원 {gone}명을 해고했다. (선원 {Crew:0}명)");
    }

    /// <summary>
    /// 이 도시 주점의 차림 — 클라이언트의 차림 표(37)에서 도시마다 여덟 가지(술 셋 · 요리 넷 · 음료 하나).
    /// 어느 도시가 무엇을 내는지는 클라이언트에 없어 도시 번호로 골라 낸 것이다(지은 것). 값과 효과도 지은 것이다.
    /// </summary>
    public List<Dho.Data.TavernDish> TavernMenuHere()
    {
        var pick = new Random(City.Id * 7919);
        List<Dho.Data.TavernDish> Some(int kind, int count) => Data.TavernMenu.Where(m => m.Kind == kind).OrderBy(_ => pick.Next()).Take(count).OrderBy(m => m.Id).ToList();
        return [.. Some(0, 3), .. Some(1, 4), .. Some(2, 1)];
    }

    public static readonly string[] DishKinds = ["술", "요리", "음료", "물담배"];
    public static int DishPrice(Dho.Data.TavernDish dish) => dish.Kind switch { 0 => 300, 1 => 500, _ => 150 } + dish.Id % 7 * 40;
    public static string DishNote(Dho.Data.TavernDish dish) => dish.Kind switch { 0 => "피로 −15 · 행동력 +20", 1 => "행동력 +60", _ => "행동력 +25" };

    public void OrderDish(Dho.Data.TavernDish dish)
    {
        if (Mode != Mode.Port || Money < DishPrice(dish)) return;
        if (Vigour >= MaxVigour && (dish.Kind != 0 || Fatigue <= 0)) { Say($"{dish.Name} — 지금은 배가 부르다."); Cues.Enqueue("Error"); return; }
        if (Stuffed && dish.Kind == 1) { Say($"{dish.Name} — 만복 상태라 더 먹을 수 없다(남은 시간 {LeftText(StuffedLeft)} · 위장약으로 푼다)."); Cues.Enqueue("Error"); return; }
        Money -= DishPrice(dish);
        if (dish.Kind == 0) Fatigue = Math.Max(0, Fatigue - 15);
        GainVigour(dish.Kind switch { 0 => 20, 1 => 60, _ => 25 } * (1 + Study("FoodGain")));
        if (dish.Kind == 1) { Studied("Course"); MaybeStuffed(); }
        Cues.Enqueue(dish.Kind == 0 ? "Drunk" : "Eat");
        Say($"{dish.Name}을(를) {(dish.Kind == 1 ? "먹었다" : "마셨다")}. ({DishPrice(dish):N0} 두캇)");
    }

    /// <summary>주점에서 한턱낸다 — 선원 수만큼 술값을 내고 피로를 푼다.</summary>
    // 「대화술」(설명: 「주점 종업원에게 모험담을 얘기하여 친밀해 질 수 있다」) — 친해진 만큼 한턱 값이 랭크마다 3% 싸진다(45%까지, 지은 값. 원본의 종업원 친밀도는 없다)
    public int TreatCost => (int)((200 + (int)Crew * 20) * (1 - Math.Min(0.45, Bonus("Chat"))));

    /// <summary>「노 젓기」(설명: 「조력을 가진 배의 속도가 빨라진다」) — 노가 있는 배만, 랭크마다 +2%(3할까지, 지은 값).</summary>
    /// <summary>
    /// 「돛 조종」의 항해속도 보너스 — 「홀수 랭크마다 1% (돛 조종 15랭 = 8% · 장비 · 부관까지 19랭 = 10%)」(사용자가 준 항해속도 글, 2026-10-08).
    /// 전에는 랭크마다 3%(지은 값)였다. 스킬이 없으면 0.
    /// </summary>
    public double SailTrim => Data.SkillRules.Find(r => r.Effect == "Speed") is { } trim && AutoSailing && Rank(trim.SkillId) is > 0 and var rank ? (rank + 1) / 2 * 0.01 : 0;      // 저절로 듣는 스킬이다(사용자가 준 글, 2026-10-11: 「항해 속도를 상승시켜주는 자동효과 스킬로 변경」) — 켜지 않아도, 행동력 없이
    /// <summary>돛 조종을 익혔는가 — 익혔으면 돛을 펴는 것만으로 Auto Sailing 에 든다.</summary>
    public bool KnowsSailTrim => Data.SkillRules.Find(r => r.Effect == "Speed") is { } trim && Rank(trim.SkillId) > 0;
    public double RowBoost => Stats.Rowing > 0 ? Math.Min(0.3, Bonus("Row")) : 0;
    public void Treat()
    {
        if (Mode != Mode.Port || Money < TreatCost || (Fatigue <= 0 && Vigour >= MaxVigour)) return;
        Money -= TreatCost;
        Fatigue = Math.Max(0, Fatigue - 40);
        GainVigour(MaxVigour);                      // 주점에서 먹고 마시면 행동력이 다 찬다
        Say($"선원들에게 한턱냈다. 피로가 풀렸다. ({TreatCost:N0} 두캇)");
        TrainEffect("Chat", 15);
        Cues.Enqueue("Drunk");
    }

    /// <summary>경험치로 셈한 레벨과, 다음 레벨까지 남은 경험치. 원본의 레벨 표를 몰라 지은 것이다(레벨 n 까지 50 × n²).</summary>
    public const int LevelCap = 90;
    public static (int Level, int Next) LevelOf(int exp)
    {
        // 레벨은 1 에서 시작하고 상한이 있다 — 상한의 수(90)는 지은 것이다
        int level = Math.Min(LevelCap, 1 + (int)Math.Sqrt(Math.Max(0, exp) / 50.0));
        return (level, level >= LevelCap ? 0 : 50 * level * level - Math.Max(0, exp));
    }

    /// <summary>의뢰를 주는 곳의 이름 — 조합 건물이 있는 도시는 열세 곳뿐이고 나머지는 의뢰 중개인이 준다.</summary>
    public string GuildName => City.Buildings.Contains("모험가조합") ? "모험가 조합" : "의뢰 중개인";

    public string CityName(int id) => _cities.TryGetValue(id, out var city) ? city.Name : $"도시 {id}";

    /// <summary>기록에 줄이 들어온 횟수 — 기록 창이 새 줄을 알아채는 데 쓴다(가득 찬 뒤에는 줄 수가 안 변한다).</summary>
    public int LogSerial { get; private set; }

    public void Say(string line)
    {
        Log.Add(Korean.Particles(line));
        if (Log.Count > 200) Log.RemoveAt(0);       // 옛 줄부터 지운다
        LogSerial++;
    }

    // ── 항구 ─────────────────────────────────────────────────────────────────

    private void MoorAt(CityData city)
    {
        _skillOn.Clear();                        // 켜 둔 스킬은 뭍에 닿으면 꺼진다
        City = city;
        _inlandFrom = null;
        TownView = false;
        (Interior, InteriorName) = (0, "");
        ShipX = city.SeaX;
        ShipY = city.SeaY;
        Sail = 0;
        Knots = 0;
        // 뭍을 등지고 선다
        Heading = TargetHeading = Normalize(Math.Atan2(WorldMap.DeltaX(city.X, city.SeaX), -(city.SeaY - city.Y)));
        Mode = Mode.Port;
    }

    public void Depart()
    {
        _translated.Clear();      // 번역메모는 떠나면 끝난다
        if (Mode != Mode.Port) return;
        if (_inlandFrom is { } moored) { Say($"{City.Name}에는 항구가 없다 — 마차로 {moored.Name}에 돌아가야 출항할 수 있다."); Cues.Enqueue("Error"); return; }
        TownView = false;
        (Interior, InteriorName) = (0, "");
        Mode = Mode.Sea;
        Dialog = Dialog.None;
        SecondsAtSea = 0;
        Sail = 1;
        _crewNoted = -1;      // 항구에서 달라진 선원 수는 「줄었다」로 치지 않는다
        _zoneNoted = "";
        Say($"{City.Name}을(를) 출항했다.");
        RouteMakingDeparts();
        // 옵션: 출항하면 돛 조종을 켠다 — 스킬이 없거나 못 쓸 때(행동력 부족 따위)는 조용히 넘어간다
    }

    /// <summary>항구 앞바다에 있으면 그 도시.</summary>
    public CityData? PortInReach()
    {
        if (Mode != Mode.Sea) return null;
        // 항구의 바다 쪽 자리에서 입항 거리 안이거나, 도시 그 자체(뭍의 자리)에서 그 곱절 안이면 닿은 것으로 친다 — 도시가 뭍 안쪽에 그려진 항구(안평)는
        // 바다 쪽 자리가 한쪽 물가에만 있어, 다른 쪽 물가로 다가가면 도시가 눈앞인데 입항이 안 떴다(사용자, 2026-10-11). 여럿이면 가장 가까운 것
        CityData? near = null;
        double nearest = double.MaxValue;
        foreach (var city in Data.Cities)
        {
            if (city.SeaX == 0 && city.SeaY == 0) continue;
            double dx = WorldMap.DeltaX(ShipX, city.SeaX), dy = city.SeaY - ShipY, tx = WorldMap.DeltaX(ShipX, city.X), ty = city.Y - ShipY;
            double far = Math.Min(Math.Sqrt(dx * dx + dy * dy), Math.Sqrt(tx * tx + ty * ty) / 2);
            if (far < Settings.PortRange && far < nearest) (near, nearest) = (city, far);
        }
        return near;
    }

    // 자동 항로의 도시 목록 앞에 세우는 것 — 즐겨찾는 도시(목록에서 오른쪽 단추로 켜고 끈다)와 최근에 입항한 도시(새것부터 열둘)
    public List<int> RecentCities { get; } = [];
    public HashSet<int> FavoriteCities { get; } = [];
    private const int RecentCityLimit = 12;

    private void VisitedCity(int city)
    {
        RecentCities.Remove(city);
        RecentCities.Insert(0, city);
        if (RecentCities.Count > RecentCityLimit) RecentCities.RemoveRange(RecentCityLimit, RecentCities.Count - RecentCityLimit);
    }

    public void ToggleFavoriteCity(int city) { if (!FavoriteCities.Remove(city)) FavoriteCities.Add(city); }

    public void EnterPort()
    {
        if (PortInReach() is not { } city) return;
        if (Battle is { Result: null }) { Say("싸우는 중에는 입항할 수 없다."); Cues.Enqueue("Error"); return; }
        if (PermitMissing(city) is { } lacking) { Say($"{city.Name} — {lacking}으로의 입항 허가가 없다."); Cues.Enqueue("Error"); return; }
        int days = DaysAtSea;
        RouteMakingArrives(city);
        MoorAt(city);
        VisitedCity(city.Id);
        Say($"{city.Name}에 입항했다. (항해 {days}일)");
        DeliverTow();
        HearLanguage();
        DiscoverPort(city);
        // 나가자마자 되돌아온 것(하루도 안 지난 항해)은 연구의 항해로 안 센다 — 제자리에서 논문이 써지지 않게(하루는 지은 문턱)
        if (days >= 1) Studied("Voyage");
        if (days >= 1 && OnSteamship) Studied("SteamVoyage");
        if (days >= 1 && (Bonus("Watch") > 0 || Bonus("Lookout") > 0)) Studied("Patrol");      // 연구 과제 「순시 항해」 — 「경계，감시 스킬을 사용해 항해」: 게임의 두 스킬은 늘 듣는 것이라, 가진 채 항해를 마치면 센다(짐작)
        if (days >= 1) GainMastery();
        if (days >= 15) Studied("LongVoyage");
        if (days >= 40) Studied("UltraVoyage");      // 연구 과제 「초 장거리 항해」 — 설명에는 「(초 장거리)」뿐이라 40일은 지은 값
        RestInPort();
        OrderOnArrive();
    }

    // ── 의뢰 ─────────────────────────────────────────────────────────────────

    /// <summary>이 도시의 조합이 내놓는 의뢰 — 아직 끝내지 않았고 지금 받아 둔 것도 아닌 것.</summary>
    public IEnumerable<QuestData> QuestsHere() =>
        Data.Quests.Where(q => q.CityId == City.Id && !_done.Contains(q.Id) && q != Quest).Concat(MadeQuestsHere());

    public bool CanReportHere =>
        Mode == Mode.Port && Quest != null && QuestStage == QuestStage.Discovered && Quest.CityId == City.Id;

    public void AcceptQuest()
    {
        if (Quest != null || Offered == null || Offered.CityId != City.Id) return;
        if (AcceptBlocker(Offered) is { } tongue) { Say(tongue); Cues.Enqueue("Error"); return; }
        Quest = Offered;
        Offered = null;
        Cues.Enqueue("Quest");
        QuestStage = QuestStage.Accepted;
        Money += Quest.Advance;
        Dialog = Dialog.None;
        Say($"의뢰 「{Quest.Title}」을(를) 받았다. 선금 {Quest.Advance:N0} 두캇.");
        Say(Quest.Hint);
        if (Quest.SeaZone == 0 && Quest.SeaX == 0 && Quest.SearchCity == 0 && QuestLanding is not { X: not 0 }) Say("※ 이 의뢰의 상륙지 자리가 아직 없다. 개발도구에서 찍어야 한다.");
    }

    /// <summary>대본용 — 생태 조사로 찾는(생물 갈래) 의뢰 가운데 찾는 랭크가 most 이하이고 상륙지 자리가 있는 첫 의뢰를 받은 것으로 한다.</summary>
    public void TakeBeastQuestForTest(int most)
    {
        foreach (var quest in Data.Quests.Concat(MadeQuests))
        {
            (Quest, QuestStage) = (quest, QuestStage.Accepted);
            if (QuestDiscovery is { Kind: >= 7 and <= 14 } && (quest.FindRank > 0 ? quest.FindRank : quest.Rank) - 2 <= most && quest.Rank > 0 && (QuestLanding is { X: not 0 } || quest.SeaX > 0 || quest.SearchCity > 0))
            {
                Say($"(시험) 의뢰 「{quest.Title}」 — {QuestDiscovery.Name}(갈래 {QuestDiscovery.Kind}), 필요 랭크 {quest.Rank} · 찾는 랭크 {quest.FindRank}");
                return;
            }
        }
        (Quest, QuestStage) = (null, QuestStage.None);
        Say($"(시험) 맞는 의뢰가 없다 — 의뢰 {Data.Quests.Count} + {MadeQuests.Count}건, 생물 갈래 {MadeQuests.Count(q => Data.Discoveries.Find(d => d.Id == q.DiscoveryId) is { Kind: >= 7 and <= 14 })}건, 그 가운데 찾는 랭크가 맞는 것 {MadeQuests.Count(q => Data.Discoveries.Find(d => d.Id == q.DiscoveryId) is { Kind: >= 7 and <= 14 } && (q.FindRank > 0 ? q.FindRank : q.Rank) - 2 <= most)}건");
    }

    public bool SiteInReach()
    {
        if (Mode != Mode.Sea || QuestStage != QuestStage.Accepted || QuestLanding is not { X: not 0 } site) return false;
        double dx = WorldMap.DeltaX(ShipX, site.X), dy = site.Y - ShipY;
        return dx * dx + dy * dy < Settings.LandingRange * Settings.LandingRange;
    }

    /// <summary>바다에서 찾는 의뢰의 해역 안에 있는가.</summary>
    public bool SeaSiteInReach() =>
        Mode == Mode.Sea && QuestStage == QuestStage.Accepted && Quest is { } quest &&
        (quest.SeaX > 0 ? QuestSeaFar < SeaSpotReach : quest.SeaZone > 0 && Zones.ZoneAt(ShipX, ShipY) == quest.SeaZone);

    /// <summary>좌표가 있는 바다 의뢰의 자리에서 이만큼 안이면 살필 수 있다(세계 좌표 — 지은 값).</summary>
    public const double SeaSpotReach = 12;
    public double QuestSeaFar => Quest is { SeaX: > 0 } spot ? Math.Sqrt(Math.Pow(WorldMap.DeltaX(ShipX, spot.SeaX), 2) + Math.Pow(spot.SeaY - ShipY, 2)) : double.MaxValue;

    /// <summary>받은 바다 의뢰의 자리까지의 방향과 거리 — 화면 왼쪽 위에 보인다.</summary>
    public string QuestSeaNote()
    {
        if (QuestStage != QuestStage.Accepted || Quest is not { SeaX: > 0 } spot) return "";
        string[] winds = ["북", "북동", "동", "남동", "남", "남서", "서", "북서"];
        double bearing = Math.Atan2(WorldMap.DeltaX(ShipX, spot.SeaX), -(spot.SeaY - ShipY));
        return $"의뢰 — ({spot.SeaX}, {spot.SeaY})  {winds[(int)Math.Round((bearing / Math.Tau * 8 + 8) % 8) % 8]}쪽 {QuestSeaFar:0}";
    }

    /// <summary>바다에서 둘레를 살핀다(F) — 찾는 스킬 · 감정 스킬의 랭크가 차면 발견한다. 한 번에 행동력 10(지은 값).</summary>
    public void SearchAtSea()
    {
        if (!SeaSiteInReach() || Battle is { Result: null }) return;
        if (SearchBlocker() is { } lacking) { Say($"아무것도 찾지 못했다. ({lacking} 필요)"); Cues.Enqueue("Error"); return; }
        // 별 따위는 밤에만, 날씨가 거칠지 않을 때만 보인다(원본의 「荒天以外の夜」 — 흐린 것은 괜찮다)
        if (Quest is { NightOnly: true })
        {
            if (!IsNight) { Say("아직 밝아서 보이지 않는다 — 밤을 기다린다."); Cues.Enqueue("Error"); return; }
            if (Weather == Weather.Storm) { Say("날씨가 거칠어 하늘이 보이지 않는다."); Cues.Enqueue("Error"); return; }
        }
        // 찾는 스킬(인식 · 탐색 · 생태 조사)의 행동력 — 자료로는 5(일본 위키), 익힌 것 가운데 가장 적은 값
        if (!SpendVigour(Data.SkillRules.Where(r => r.Effect == "Find" && Rank(r.SkillId) > 0).Select(VigourCost).DefaultIfEmpty(10).Min())) { Say("행동력이 모자라다."); Cues.Enqueue("Error"); return; }
        QuestStage = QuestStage.Discovered;
        Dialog = Dialog.Discovery;
        if (QuestDiscovery is not { } found) return;
        Found.Add(found.Id);
        Say($"{found.Name}을(를) 발견했다!");
        Say($"모험 경험 {found.Exp}, 모험 명성 {found.Fame}을(를) 얻었다.");
        GainExp(0, found.Exp, found.Fame);
        TrainDiscovery(found);
    }

    /// <summary>도시 안에서 찾는 의뢰의 그 도시에 와 있는가.</summary>
    public bool CitySiteHere => Mode == Mode.Port && QuestStage == QuestStage.Accepted && Quest is { SearchCity: > 0 } quest && quest.SearchCity == City.Id;

    /// <summary>도시 안을 탐색한다 — 원본은 교회 · 서고 따위의 한 자리에서 스킬을 쓴다. 여기서는 그 도시의 항구에서 단추 하나로 한다.</summary>
    public void SearchInCity()
    {
        if (!CitySiteHere) return;
        if (SearchBlocker() is { } lacking) { Say($"아무것도 찾지 못했다. ({lacking} 필요)"); Cues.Enqueue("Error"); return; }
        QuestStage = QuestStage.Discovered;
        Dialog = Dialog.Discovery;
        if (QuestDiscovery is not { } found) return;
        Found.Add(found.Id);
        Say($"{found.Name}을(를) 발견했다!");
        Say($"모험 경험 {found.Exp}, 모험 명성 {found.Fame}을(를) 얻었다.");
        GainExp(0, found.Exp, found.Fame);
        TrainDiscovery(found);
    }

    public void Land()
    {
        if (!SiteInReach() || Battle is { Result: null }) return;
        _siteCleared = false;
        Sail = 0;
        Knots = 0;
        Dialog = Dialog.Landing;
        Say($"{QuestLanding!.Name}에 상륙했다.");
    }

    public void Search()
    {
        if (Dialog != Dialog.Landing || Quest == null) return;
        if (SearchBlocker() is { } lacking)
        {
            Say($"아무것도 찾지 못했다. ({lacking} 필요)");
            return;
        }
        if (LandFoeAppears()) return;            // 도적 · 맹수가 막아섰다 — 물리친 뒤에 다시 탐색한다
        QuestStage = QuestStage.Discovered;
        Dialog = Dialog.Discovery;
        if (QuestDiscovery is { } found)
        {
            Found.Add(found.Id);
            Say($"{found.Name}을(를) 발견했다!");
            Say($"모험 경험 {found.Exp}, 모험 명성 {found.Fame}을(를) 얻었다.");
            GainExp(0, found.Exp, found.Fame);
            TrainDiscovery(found);
        }
    }

    /// <summary>방금 보고한 의뢰 — 보고 창이 쓴다.</summary>
    public QuestData? Reported { get; private set; }
    public DiscoveryData? ReportedDiscovery { get; private set; }

    public void Report()
    {
        if (!CanReportHere) return;
        Reported = Quest;
        ReportedDiscovery = QuestDiscovery;
        Cues.Enqueue("Done");
        Money += Quest!.Reward;
        _done.Add(Quest.Id);
        OrderOnReport();
        Studied("Discover", 1, Quest.Rank, QuestDiscovery?.Kind ?? 0);
        Say($"의뢰 「{Quest.Title}」을(를) 보고했다. 보수 {Quest.Reward:N0} 두캇.");
        // 의뢰마다 받는 아이템(gvdb 의 「入手アイテム」 — 거의 의뢰 알선서 몇 장)
        if (Quest.RewardItem > 0)
        {
            Items[Quest.RewardItem] = Items.GetValueOrDefault(Quest.RewardItem) + Quest.RewardItemCount;
            Say($"{ItemName(Quest.RewardItem)} {Quest.RewardItemCount}개를 받았다.");
        }
        Quest = null;
        QuestStage = QuestStage.None;
        Dialog = Dialog.Report;
    }

    // ── 바다 ─────────────────────────────────────────────────────────────────

    public void ChangeSail(int delta)
    {
        if (Mode != Mode.Sea || Dialog != Dialog.None) return;
        Sail = Math.Clamp(Sail + delta, 0, SailSteps);
    }

    private double _turnCued = -10;

    /// <summary>그쪽으로 뱃머리를 돌린다(바다를 눌렀을 때) — 눈에 띄게 꺾으면 선회 소리가 난다(잇달아 눌러도 띄엄띄엄).</summary>
    public void SteerTo(double heading, bool cue = true)
    {
        StopFollow("키를 잡았다");
        CancelDelegate("뱃머리를 돌렸다");
        double before = TargetHeading;
        TargetHeading = Normalize(heading);
        MarkTurn();
        // 마우스를 누른 채 끌면 목표가 조금씩만 바뀐다 — 앞의 목표뿐 아니라 지금 뱃머리와 견줘서도 눈에 띄게 꺾였으면 소리를 낸다
        double swing = Math.Max(Math.Abs(Normalize(TargetHeading - before + Math.PI) - Math.PI), Math.Abs(Normalize(TargetHeading - Heading + Math.PI) - Math.PI));
        if (!cue || Mode != Mode.Sea || swing < 0.15 || Clock - _turnCued < 1.2) return;
        _turnCued = Clock;
        Cues.Enqueue("Turn");
    }

    // ── 확인용 대본이 쓰는 것 ────────────────────────────────────────────────

    public double TimeScale { get; set; } = 1;
    public void SetSkyPhase(double phase) => SkyPhase = phase;

    /// <summary>밤인가 — 하늘의 때(0.5 가 한낮)로 본다: 해가 수평선 아래에 있는 동안.</summary>
    public bool IsNight => SkyPhase < 0.23 || SkyPhase > 0.77;
    public void GoTo(int cityId) { if (_cities.TryGetValue(cityId, out var city)) { MoorAt(city); OrderOnArrive(); DiscoverPort(city); } }
    /// <summary>내구를 0 으로 — 다음 틱에 난파한다.</summary>
    public void Sink() => Durability = 0;

    /// <summary>일시정지 — 원본에는 없지만 혼자 하는 게임이라 넣었다. 시간 · 항해 · 재해가 모두 멎는다.</summary>
    public bool Paused { get; set; }

    /// <summary>도는 빠르기(라디안/초, 오른쪽이 +)와 그것이 지금 낼 수 있는 가장 빠른 빠르기의 얼마인가(−1 ~ 1) — 배가 기우는 데 쓴다.</summary>
    public double TurnVelocity { get; private set; }
    public double TurnShare { get; private set; }

    public void Update(double dt, double steer)
    {
        if (!Created || Paused) return;
        FinishMapIfFound();
        dt *= TimeScale;
        Clock += dt;
        SkyPhase = (SkyPhase + dt / Settings.SecondsPerSkyCycle) % 1;

        // 바람과 해류는 클라이언트 자료에 없다. 해역마다 지어 둔 값(sea-climates.json)을 따라 천천히 바뀐다.
if (Dialog != Dialog.Trade && _sheetsMarked.Count > 0) _sheetsMarked.Clear();      // 교역 창이 닫혔으면(Esc 따위) 걸어 둔 발주서를 푼다
        UpdateClimate(dt);
        RestoreVigour(dt / Settings.SecondsPerDay);
        ExpireBoosts();

        AutoSave(dt);
        // 바다에서는 창을 열어도 배가 멈추지 않는다. 상륙 · 발견처럼 배를 세우고 하는 일만 멈춘다
        if (Mode != Mode.Sea) SeaShips.Clear();
        // 해전은 차례를 주고받는다 — 그동안 바다의 시간은 멎는다
        if (Mode != Mode.Sea || Dialog is Dialog.Landing or Dialog.Discovery or Dialog.Wreck or Dialog.Battle or Dialog.LandBattle or Dialog.Ashore)
        {
            Knots += (0 - Knots) * Math.Min(1, dt * 2);
            (TurnVelocity, TurnShare) = (0, 0);
            return;
        }

        int daysBefore = DaysAtSea;
        SecondsAtSea += dt;
        if (DaysAtSea != daysBefore) { Say($"항해 {DaysAtSea}일째."); BurnCoal(); }
        UpdateHazards(dt);
        if (Mode != Mode.Sea) return;            // 난파해서 항구로 떠밀려 갔다
        TickSkills();

        UpdateDelegate(dt, steer);
        if (steer != 0) StopFollow("키를 잡았다");
        TickFollow();
        CrewNotice();
        ZoneNotice();
        // 조타 글쇠 — 설정의 각(1도 단위)이 있으면 한 번 누를 때 그만큼만 꺾고(누르고 있으면 0.25초마다 되풀이), 0 이면 누르는 동안 계속 돈다
        if (steer != 0 && Settings.SteerStep > 0)
        {
            if (!_steerHeld || Clock >= _steerRepeat)
            {
                TargetHeading = Normalize(TargetHeading + Math.Sign(steer) * Settings.SteerStep * (SteerDouble ? 2 : 1) * Math.PI / 180);
                _steerRepeat = Clock + (_steerHeld ? 0.25 : 0.5);
            }
        }
        else if (steer != 0) TargetHeading = Normalize(Heading + steer * 0.6);
        // 글쇠로 꺾던 키를 놓은 자리를 조타 기록에 남긴다
        if (steer == 0 && _steerHeld) MarkTurn();
        _steerHeld = steer != 0;
        // 선회 — 키를 꺾는다고 바로 돌지 않는다. 도는 빠르기가 서서히 붙고 서서히 죽는다(큰 배일수록 굼뜨다).
        // 가장 빠른 빠르기는 배의 선회 성능에 비례하고(선회 12 인 배가 초당 14°쯤, 반 바퀴에 13초 남짓),
        // 배가 서 있으면 키가 잘 안 듣고, 돛을 다 펴면 덜 돈다 — 돛을 줄이면 잘 돈다. 값은 지은 것이다.
        double turn = Normalize(TargetHeading - Heading + Math.PI) - Math.PI;
        double turnRate = Settings.TurnRate * 0.28 * Stats.TurnFactor * (1 + Bonus("Turn")) * (1 + Option("Turn")) * (1 + Study("Turn")) * DashTurn
                          * (0.35 + 0.65 * Math.Min(1, Knots / 4)) * (1 - 0.25 * Sail / SailSteps);
        double wanted = Math.Clamp(turn * 1.6, -turnRate, turnRate);            // 목표에 가까워지면 미리 늦춘다
        double gain = turnRate / (0.9 + 0.5 / Math.Max(0.4, Stats.TurnFactor)) * dt;      // 빠르기가 다 붙기까지 1.3 ~ 2초
        TurnVelocity += Math.Clamp(wanted - TurnVelocity, -gain, gain);
        Heading = Normalize(Heading + TurnVelocity * dt);
        TurnShare = turnRate > 1e-6 ? Math.Clamp(TurnVelocity / turnRate, -1, 1) : 0;
        if (Sail > 0)
        {
            double days = dt / Settings.SecondsPerDay;
            TrainEffect("Speed", 12 * days);
            if (Stats.Rowing > 0) TrainEffect("Row", 10 * days);
            if (FormBonus("FormSail") > 0) TrainEffect("FormSail", 6 * days);
            if (FormBonus("FormKeep") > 0) TrainEffect("FormKeep", 6 * days);
            if (CanSurvey) TrainEffect("Survey", 8 * days);      // 측량은 켜 두었을 때만 오른다(꺼도 오르던 것 — 사용자, 2026-10-09)
            if (Math.Abs(turn) > 0.05) TrainEffect("Turn", 30 * days);
        }

        // 돛이 받는 바람: 뒤바람·옆바람에서 빠르고 맞바람에서 느리다
        double off = Math.Cos(Heading - WindDirection);             // 1 = 순풍
        double windFactor = WindFactor(off);
        // 선원이 모자라거나 재해가 있으면 느려진다
        double hands = Math.Clamp(Crew / Stats.MinCrew, 0.3, 1);
        // 급하게 돌면 그만큼 속도가 죽는다
        double target = Stats.Knots * Sail / SailSteps * windFactor * hands * DisasterSpeedFactor() * (1 - 0.3 * Math.Abs(TurnShare))
                        * SteamSpeed * (1 + SailTrim) * (1 + GearEffect("Speed") * 0.02) * (1 + RowBoost) * (1 + Math.Min(0.2, FormBonus("FormSail"))) * TowSpeed * DelegateBoost * PartSpeed * AideSpeed * (1 + Option("Speed")) * DashSpeed * (1 + BoostSpeed) * (1 + Study("Speed"));
        Knots += (target - Knots) * Math.Min(1, dt * 0.8 * SteamHaste);

        double distance = Knots * Settings.UnitsPerKnotSecond * dt;
        // 해류가 배를 떠민다 — 닻을 내리고 있으면 안 밀린다
        double drift = Sail > 0 ? Settings.UnitsPerKnotSecond * dt : 0;
        double nextX = ShipX + Math.Sin(Heading) * distance + _currentX * drift;
        double nextY = ShipY - Math.Cos(Heading) * distance - _currentY * drift;
        // 해류가 뭍 쪽으로 밀어 막힌 것이면 해류 몫만 뺀다 — 뱃머리 쪽이 바다인데도 해류 때문에 꼼짝 못 하던 것을 푼다(뭍이 떠밀림을 막는다고 본다)
        if (Blocked(nextX, nextY) && !Blocked(ShipX + Math.Sin(Heading) * distance, ShipY - Math.Cos(Heading) * distance))
            (nextX, nextY) = (ShipX + Math.Sin(Heading) * distance, ShipY - Math.Cos(Heading) * distance);
        if (Blocked(nextX, nextY))
        {
            if (Knots > 1) Say("육지에 막혔다. 뱃머리를 돌려야 한다.");
            if (Environment.GetEnvironmentVariable("DHO_FOLLOW") != null && Clock - _followSaidAt > 2.5) Say($"(시험막힘) dt {dt:0.000} 거리 {distance:0.00} 떠밀림 {drift:0.00} 속도 {Knots:0.00} 낼속도 {target:0.00} 다음 {nextX:0.0},{nextY:0.0} 땅 {Map.IsLand(nextX, nextY)} 앞 {Map.IsLand(nextX + Math.Sin(Heading) * 3, nextY - Math.Cos(Heading) * 3)}");
            Knots = 0;
            if (!TurnFollow) Sail = Math.Min(Sail, 1);      // 항로를 따라가는 중에는 스스로 비켜 가니 돛을 줄이지 않는다(줄이면 그 뒤 내내 느리다)
        }
        else
        {
            ShipX = WorldMap.WrapX(nextX);
            ShipY = nextY;
            MarkTrack();
        }
        UpdateSeaShips(dt);
    }

    /// <summary>
    /// 시험: 지금 배의 속도 식(위의 target)을 곱마다 풀어 적는다 — 뱃머리를 바람에 대한 각(0 = 순풍 · 180 = 맞바람)으로 놓고, 돛을 다 편 것으로 친다.
    /// </summary>
    public string SpeedPartsForTest(double offDegrees)
    {
        double windFactor = WindFactor(Math.Cos(offDegrees * Math.PI / 180));
        double hands = Math.Clamp(Crew / Stats.MinCrew, 0.3, 1);
        var parts = new (string Name, double Value)[]
        {
            ("배 속도(노트)", Stats.Knots), ("돛이 받는 바람(1 + 풍향 가중치 × 풍속 단계)", windFactor), ("선원", hands), ("재해", DisasterSpeedFactor()),
            ("증기", SteamSpeed), ("돛 조정", 1 + SailTrim), ("장비 효과", 1 + GearEffect("Speed") * 0.02), ("노 젓기", 1 + RowBoost), ("진형", 1 + Math.Min(0.2, FormBonus("FormSail"))),
            ("예항", TowSpeed), ("위임", DelegateBoost), ("부품", PartSpeed), ("부관", AideSpeed), ("옵션 스킬", 1 + Option("Speed")), ("급가속", DashSpeed), ("부스트", 1 + BoostSpeed), ("대학", 1 + Study("Speed")),
        };
        double total = parts.Aggregate(1.0, (sum, p) => sum * p.Value);
        return $"{Ship.Name} 강화 {Work.Times} Grade {Work.Grade} 세로 {Stats.VerticalSail} 가로 {Stats.HorizontalSail} 내파 {Stats.WaveResist} 선원 {Crew:0}/{Stats.MinCrew} 바람 {WindKnots:0.#}노트 각 {offDegrees:0}도 → {total:0.00}노트\n  "
            + string.Join(" × ", parts.Where(p => Math.Abs(p.Value - 1) > 1e-6).Select(p => $"{p.Name} {p.Value:0.###}"));
    }

    /// <summary>
    /// 돛이 받는 바람 — 배 속도에 곱한다: 1 + 풍향 가중치 × 풍속 단계.
    /// 사용자가 준 측정 글(인벤 「가로돛, 세로돛, 속도간의 상관관계」, 2022-09-28 — 대항해시대 오리진에서 잰 것)의 표:
    /// 속도 = 풍향별 가중치 × 풍속 + 기본 속도, 가중치 ÷ 기본 속도가 순풍 0.053 ~ 0.082(가로돛 비중이 클수록 크다) · 측순풍 0.026 ~ 0.029 · 측역풍 0 안팎 · 역풍 −0.017 ~ −0.035(가로돛 비중이 클수록 더 깎인다).
    /// 다섯 척의 값에 맞춘 직선(짐작): 순풍 0.045 + 0.055 × 가로돛 비중, 측순풍 0.028, 측역풍 0, 역풍 −(0.014 + 0.030 × 가로돛 비중) — 그 사이 각도는 곧게 잇는다(측순풍 45° · 측역풍 135° 로 봄).
    /// 풍속 단계 = 풍속(노트) ÷ 3 은 지은 값(글의 풍속 1 ~ 4 가 이 게임의 몇 노트인지 모른다 — 보통 바람 9노트를 3 으로 봤다).
    /// </summary>
    public double WindFactor(double off)
    {
        double v = Math.Max(0, Stats.VerticalSail), h = Math.Max(0, Stats.HorizontalSail);
        double square = v + h <= 0 ? 0.4 : h / (v + h);
        double angle = Math.Acos(Math.Clamp(off, -1, 1)) * 180 / Math.PI;      // 0 = 순풍, 180 = 역풍
        double fair = 0.045 + 0.055 * square, foul = -(0.014 + 0.030 * square);
        double weight = angle <= 45 ? fair + (0.028 - fair) * angle / 45
            : angle <= 135 ? 0.028 * (135 - angle) / 90
            : foul * (angle - 135) / 45;
        return Math.Max(0.3, 1 + weight * WindKnots / 3);
    }

    /// <summary>지금 뱃머리에서 돛이 받는 바람(%) — 화면의 바람 줄에 보인다.</summary>
    /// <summary>
    /// 화면의 「Auto Sailing !!」 — 돛 조종을 익혔고 돛을 다 폈으면 바로 든다(사용자, 2026-10-11: 「돛 전개 되면 오토세일링 되면서 돛 조종 랭크에 맞게 항속이 올라가야지」;
    /// 나무위키: 「돛 조종 스킬을 배운 상태에서 돛을 전개하면 무조건 Auto Sailing 모드」). 돛 조종의 속도 덤(홀수 랭크마다 +1%)은 이 상태일 때 붙는다.
    /// 전에는 제 속도에 다다라야 들고 급선회 · 맞바람에 풀렸다 — 뺐다.
    /// </summary>
    public bool AutoSailing => Mode == Mode.Sea && KnowsSailTrim && Sail >= SailSteps;

    public int WindShare => (int)Math.Round(WindFactor(Math.Cos(Heading - WindDirection)) * 100);

    private bool Blocked(double x, double y)
    {
        // 항구 앞 자리는 판정 지도에서 뭍에 걸치기도 한다 — 이미 뭍 칸이면 빠져나가게 둔다
        if (Map.IsLand(ShipX, ShipY)) return false;
        // 뱃머리 조금 앞까지 본다
        double ahead = 3;
        return Map.IsLand(x, y) || Map.IsLand(x + Math.Sin(Heading) * ahead, y - Math.Cos(Heading) * ahead);
    }

    private static double Normalize(double angle) => (angle % Math.Tau + Math.Tau) % Math.Tau;
}
