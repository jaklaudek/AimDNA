package main

import (
	"encoding/json"
	"flag"
	"fmt"
	"log"
	"math"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"time"

	demoinfocs "github.com/markus-wa/demoinfocs-golang/v5/pkg/demoinfocs"
	common "github.com/markus-wa/demoinfocs-golang/v5/pkg/demoinfocs/common"
	"github.com/markus-wa/demoinfocs-golang/v5/pkg/demoinfocs/constants"
	events "github.com/markus-wa/demoinfocs-golang/v5/pkg/demoinfocs/events"
	"github.com/markus-wa/demoinfocs-golang/v5/pkg/demoinfocs/msg"
	st "github.com/markus-wa/demoinfocs-golang/v5/pkg/demoinfocs/sendtables"
)

// ---------------------------------------------------------------------------
// JSON output DTOs – PascalCase tags to match C# System.Text.Json defaults.
// Fields present in the old C# parser are kept exactly as-is for backward
// compatibility; new fields are additive (C# ignores unknowns).
// ---------------------------------------------------------------------------

type DemoParseResult struct {
	DemoPath            string       `json:"DemoPath"`
	ParsedAtUtc         string       `json:"ParsedAtUtc"`
	ParserEngine        string       `json:"ParserEngine"`
	DemoVersionName     *string      `json:"DemoVersionName"`
	MapName             *string      `json:"MapName"`
	ServerName          *string      `json:"ServerName"`
	ClientName          *string      `json:"ClientName"`
	TickCount           *int         `json:"TickCount"`
	PlaybackTicks       *int         `json:"PlaybackTicks"`
	PlaybackTimeSeconds *float64     `json:"PlaybackTimeSeconds"`
	TickRate            float64      `json:"TickRate"`
	IsTvRecording       *bool        `json:"IsTvRecording"`
	// Valve game_type / game_mode convars (e.g. Wingman = 0/2, Competitive = 0/1).
	GameType      *int   `json:"GameType"`
	GameMode      *int   `json:"GameMode"`
	GameModeLabel string `json:"GameModeLabel"`
	Players             []DemoPlayer `json:"Players"`
	RoundStartTicks     []int        `json:"RoundStartTicks"`
	MatchStartTick      *int         `json:"MatchStartTick"`
	// MatchStartTickRaw may be negative when the match went live before recording began.
	MatchStartTickRaw  *int                `json:"MatchStartTickRaw"`
	MatchStartSource   string              `json:"MatchStartSource"`
	WeaponFireEvents   []WeaponFireEvent   `json:"WeaponFireEvents"`
	PlayerStateSamples []PlayerStateSample `json:"PlayerStateSamples"`
	CombatEvents       []CombatEvent       `json:"CombatEvents"`
	LocalPlayerHints   []LocalPlayerHint   `json:"LocalPlayerHints"`
	UtilityEvents      []UtilityEvent      `json:"UtilityEvents"`
	ObjectiveEvents    []ObjectiveEvent    `json:"ObjectiveEvents"`
	BehavioralProfiles []BehavioralProfile `json:"BehavioralProfiles"`
	GrenadeEvents      []GrenadeEvent      `json:"GrenadeEvents"`
	EconomySnapshots   []EconomySnapshot   `json:"EconomySnapshots"`
	RoundEndEvents     []RoundEndEvent     `json:"RoundEndEvents"`
	WeaponSkinUsages   []WeaponSkinUsage   `json:"WeaponSkinUsages"`
}

// Players are identified by UserId (unique per connected slot, bots included) and
// EntityId (controller entity index). SteamId is null for bots.
type DemoPlayer struct {
	Name     string  `json:"Name"`
	SteamId  *uint64 `json:"SteamId"`
	UserId   *int    `json:"UserId"`
	Team     string  `json:"Team"`
	EntityId *int    `json:"EntityId"`
	IsBot    bool    `json:"IsBot"`
}

type WeaponFireEvent struct {
	Tick       *int    `json:"Tick"`
	PlayerName *string `json:"PlayerName"`
	SteamId    *uint64 `json:"SteamId"`
	Weapon     *string `json:"Weapon"`
	UserId     *int    `json:"UserId"`
	EntityId   *int    `json:"EntityId"`
	// Source is "entity_hook" for shots recovered from weapon entities demoinfocs left unbound.
	Source string `json:"Source,omitempty"`
	// Shooter world position and view yaw at the moment of the shot.
	X   *float64 `json:"X,omitempty"`
	Y   *float64 `json:"Y,omitempty"`
	Z   *float64 `json:"Z,omitempty"`
	Yaw *float64 `json:"Yaw,omitempty"`
	// Skin fields (CS2 paint kit from the weapon entity). 0 / omitted = default / unknown.
	PaintKit   *int     `json:"PaintKit,omitempty"`
	PaintSeed  *int     `json:"PaintSeed,omitempty"`
	PaintWear  *float64 `json:"PaintWear,omitempty"`
	StatTrak   *int     `json:"StatTrak,omitempty"` // -1 or omit = not StatTrak; ≥0 = kill counter
	CustomName *string  `json:"CustomName,omitempty"`
}

type PlayerStateSample struct {
	Tick       *int     `json:"Tick"`
	PlayerName *string  `json:"PlayerName"`
	SteamId    *uint64  `json:"SteamId"`
	UserId     *int     `json:"UserId"`
	EntityId   *int     `json:"EntityId"`
	X          *float64 `json:"X"`
	Y          *float64 `json:"Y"`
	Z          *float64 `json:"Z"`
	Pitch      *float64 `json:"Pitch"`
	Yaw        *float64 `json:"Yaw"`
	VelocityX  *float64 `json:"VelocityX"`
	VelocityY  *float64 `json:"VelocityY"`
	IsDucking  *bool    `json:"IsDucking"`
	IsWalking  *bool    `json:"IsWalking"`
	VelocityZ  *float64 `json:"VelocityZ"`
	IsAirborne *bool    `json:"IsAirborne"`
	IsScoped   *bool    `json:"IsScoped"`
	// ZoomLevel: active weapon scope level (0 = unscoped, 1 = first zoom, 2 = second zoom); AWP/SSG 08/autosnipers.
	ZoomLevel              *int     `json:"ZoomLevel"`
	FlashDurationRemaining *float64 `json:"FlashDurationRemaining"`
	IsBlind                *bool    `json:"IsBlind"`
	Health                 *int     `json:"Health"`
	Armor                  *int     `json:"Armor"`
	Money                  *int     `json:"Money"`
	EquipmentValue         *int     `json:"EquipmentValue"`
	ActiveWeapon           *string  `json:"ActiveWeapon"`
	IsAlive                *bool    `json:"IsAlive"`
	TeamSide               *string  `json:"TeamSide"`
	// SpottedEnemySteamIds: living opponents for whom player.HasSpotted(enemy) is true
	// (server m_bSpottedByMask — radar/team spot, NOT FOV / line-of-sight).
	// FOV filter is deferred to RT v2 (config 106°×74°); leave room in consumers.
	SpottedEnemySteamIds []uint64 `json:"SpottedEnemySteamIds"`
	HasSpottedAnyEnemy   *bool    `json:"HasSpottedAnyEnemy"`
	// SpottedEnemyUserIds covers every spotted enemy, bots included (SteamIds skip bots).
	SpottedEnemyUserIds []int `json:"SpottedEnemyUserIds"`
}

type CombatEvent struct {
	EventType         string  `json:"EventType"`
	Tick              *int    `json:"Tick"`
	AttackerName      *string `json:"AttackerName"`
	AttackerSteamId   *uint64 `json:"AttackerSteamId"`
	VictimName        *string `json:"VictimName"`
	VictimSteamId     *uint64 `json:"VictimSteamId"`
	HitGroup          *int    `json:"HitGroup"`
	Damage            *int    `json:"Damage"`
	Weapon            *string `json:"Weapon"`
	PenetratedObjects *int    `json:"PenetratedObjects"`
	IsHeadshot        *bool   `json:"IsHeadshot"`
	IsWallbang        *bool   `json:"IsWallbang"`
	IsNoScope         *bool   `json:"IsNoScope"`
	IsThroughSmoke    *bool   `json:"IsThroughSmoke"`
	AttackerBlind     *bool   `json:"AttackerBlind"`
	AttackerUserId    *int    `json:"AttackerUserId"`
	VictimUserId      *int    `json:"VictimUserId"`
	// World positions of both players when the event fired (victim position on death = death spot).
	AttackerX *float64 `json:"AttackerX,omitempty"`
	AttackerY *float64 `json:"AttackerY,omitempty"`
	AttackerZ *float64 `json:"AttackerZ,omitempty"`
	VictimX   *float64 `json:"VictimX,omitempty"`
	VictimY   *float64 `json:"VictimY,omitempty"`
	VictimZ   *float64 `json:"VictimZ,omitempty"`
	// Assist data, present on player_death only.
	AssisterName    *string `json:"AssisterName,omitempty"`
	AssisterSteamId *uint64 `json:"AssisterSteamId,omitempty"`
	AssisterUserId  *int    `json:"AssisterUserId,omitempty"`
	AssistedFlash   *bool   `json:"AssistedFlash,omitempty"`
	// Skin of the attacker's weapon (paint kit). Additive — older JSON omits these.
	PaintKit   *int     `json:"PaintKit,omitempty"`
	PaintSeed  *int     `json:"PaintSeed,omitempty"`
	PaintWear  *float64 `json:"PaintWear,omitempty"`
	StatTrak   *int     `json:"StatTrak,omitempty"`
	CustomName *string  `json:"CustomName,omitempty"`
}

// WeaponSkinUsage aggregates kills (and optional fires) per player × weapon × paint kit.
// Dashboard uses this for scoreboard glow / Best Performer skin without scanning every combat row.
type WeaponSkinUsage struct {
	SteamId    *uint64  `json:"SteamId,omitempty"`
	UserId     *int     `json:"UserId,omitempty"`
	PlayerName *string  `json:"PlayerName,omitempty"`
	Weapon     string   `json:"Weapon"`
	PaintKit   int      `json:"PaintKit"`
	Kills      int      `json:"Kills"`
	Fires      int      `json:"Fires"`
	PaintWear  *float64 `json:"PaintWear,omitempty"`
	StatTrak   *int     `json:"StatTrak,omitempty"`
	CustomName *string  `json:"CustomName,omitempty"`
}

type LocalPlayerHint struct {
	SteamId         uint64 `json:"SteamId"`
	UserId          int    `json:"UserId"`
	PlayerName      string `json:"PlayerName"`
	WeaponFireCount int    `json:"WeaponFireCount"`
	HurtGivenCount  int    `json:"HurtGivenCount"`
	DeathCount      int    `json:"DeathCount"`
}

type UtilityEvent struct {
	EventType             string   `json:"EventType"`
	Tick                  *int     `json:"Tick"`
	ThrowerName           *string  `json:"ThrowerName"`
	ThrowerSteamId        *uint64  `json:"ThrowerSteamId"`
	VictimName            *string  `json:"VictimName"`
	VictimSteamId         *uint64  `json:"VictimSteamId"`
	Weapon                *string  `json:"Weapon"`
	Damage                *int     `json:"Damage"`
	EffectDurationSeconds *float64 `json:"EffectDurationSeconds"`
	ThrowerUserId         *int     `json:"ThrowerUserId"`
	VictimUserId          *int     `json:"VictimUserId"`
}

type ObjectiveEvent struct {
	EventType     string  `json:"EventType"`
	Tick          *int    `json:"Tick"`
	PlayerName    *string `json:"PlayerName"`
	PlayerSteamId *uint64 `json:"PlayerSteamId"`
	Site          *string `json:"Site"`
	HasKit        *bool   `json:"HasKit,omitempty"`
	PlayerUserId  *int    `json:"PlayerUserId"`
}

type BehavioralProfile struct {
	SteamId                   uint64  `json:"SteamId"`
	UserId                    int     `json:"UserId"`
	PlayerName                string  `json:"PlayerName"`
	Team                      string  `json:"Team"`
	Kills                     int     `json:"Kills"`
	Deaths                    int     `json:"Deaths"`
	HeadshotKills             int     `json:"HeadshotKills"`
	HeadshotPercent           float64 `json:"HeadshotPercent"`
	DamageGiven               int     `json:"DamageGiven"`
	Adr                       float64 `json:"Adr"`
	ShotsFired                int     `json:"ShotsFired"`
	HitsGiven                 int     `json:"HitsGiven"`
	EstimatedAccuracyPercent  float64 `json:"EstimatedAccuracyPercent"`
	EarlyRoundShots           int     `json:"EarlyRoundShots"`
	EntryIndexPercent         float64 `json:"EntryIndexPercent"`
	FlashCount                int     `json:"FlashCount"`
	FlashDurationGivenSeconds float64 `json:"FlashDurationGivenSeconds"`
	HeGrenadeDamage           int     `json:"HeGrenadeDamage"`
	BombPlants                int     `json:"BombPlants"`
	BombDefuses               int     `json:"BombDefuses"`
}

type GrenadeEvent struct {
	EventType      string   `json:"EventType"`
	Tick           *int     `json:"Tick"`
	ThrowerName    *string  `json:"ThrowerName"`
	ThrowerSteamId *uint64  `json:"ThrowerSteamId"`
	ThrowerUserId  *int     `json:"ThrowerUserId"`
	GrenadeType    string   `json:"GrenadeType"`
	X              *float64 `json:"X"`
	Y              *float64 `json:"Y"`
	Z              *float64 `json:"Z"`
	// ProjectileId correlates throw → flight samples → destroy (demoinfocs UniqueID).
	ProjectileId *int64 `json:"ProjectileId,omitempty"`
	// Trajectory: world samples from throw through flight (incl. densified FrameDone
	// samples) to detonate/destroy. Tick is the ingame tick of each sample.
	Trajectory []TrajectorySample `json:"Trajectory,omitempty"`
}

// TrajectorySample is one spatial sample of a grenade projectile (world coords + tick).
type TrajectorySample struct {
	Tick int     `json:"Tick"`
	X    float64 `json:"X"`
	Y    float64 `json:"Y"`
	Z    float64 `json:"Z"`
}

type EconomySnapshot struct {
	Tick          int                  `json:"Tick"`
	RoundIndex    int                  `json:"RoundIndex"`
	PlayerEconomy []PlayerEconomyEntry `json:"PlayerEconomy"`
}

type PlayerEconomyEntry struct {
	PlayerName     string `json:"PlayerName"`
	SteamId        uint64 `json:"SteamId"`
	UserId         int    `json:"UserId"`
	Team           string `json:"Team"`
	Money          int    `json:"Money"`
	EquipmentValue int    `json:"EquipmentValue"`
	// CS Rating / rank from the player controller (m_iCompetitiveRanking, m_iCompetitiveRankType):
	// RankType 11 = Premier (Rank = CS Rating), 12 = Competitive map rank (1–18), 7 = Wingman.
	Rank            int `json:"Rank"`
	RankType        int `json:"RankType"`
	CompetitiveWins int `json:"CompetitiveWins"`
}

type RoundEndEvent struct {
	Tick       int    `json:"Tick"`
	RoundIndex int    `json:"RoundIndex"`
	Winner     string `json:"Winner"`
	Reason     int    `json:"Reason"`
	CTAlive    int    `json:"CTAlive"`
	TAlive     int    `json:"TAlive"`
}

// ---------------------------------------------------------------------------
// Weapon name mapping (EquipmentType → weapon_ string for C# compatibility)
// ---------------------------------------------------------------------------

var eqTypeWeaponName = map[common.EquipmentType]string{
	common.EqP2000:        "weapon_hkp2000",
	common.EqGlock:        "weapon_glock",
	common.EqP250:         "weapon_p250",
	common.EqDeagle:       "weapon_deagle",
	common.EqFiveSeven:    "weapon_fiveseven",
	common.EqDualBerettas: "weapon_elite",
	common.EqTec9:         "weapon_tec9",
	common.EqCZ:           "weapon_cz75a",
	common.EqUSP:          "weapon_usp_silencer",
	common.EqRevolver:     "weapon_revolver",
	common.EqMP7:          "weapon_mp7",
	common.EqMP9:          "weapon_mp9",
	common.EqBizon:        "weapon_bizon",
	common.EqMac10:        "weapon_mac10",
	common.EqUMP:          "weapon_ump45",
	common.EqP90:          "weapon_p90",
	common.EqMP5:          "weapon_mp5sd",
	common.EqFamas:        "weapon_famas",
	common.EqGalil:        "weapon_galilar",
	common.EqAK47:         "weapon_ak47",
	common.EqM4A4:         "weapon_m4a1",
	common.EqM4A1:         "weapon_m4a1_silencer",
	common.EqScout:        "weapon_ssg08",
	common.EqSG556:        "weapon_sg556",
	common.EqAUG:          "weapon_aug",
	common.EqAWP:          "weapon_awp",
	common.EqScar20:       "weapon_scar20",
	common.EqG3SG1:        "weapon_g3sg1",
	common.EqNova:         "weapon_nova",
	common.EqXM1014:       "weapon_xm1014",
	common.EqSawedOff:     "weapon_sawedoff",
	common.EqMag7:         "weapon_mag7",
	common.EqM249:         "weapon_m249",
	common.EqNegev:        "weapon_negev",
	common.EqZeus:         "weapon_taser",
	common.EqKnife:        "weapon_knife",
	common.EqFlash:        "weapon_flashbang",
	common.EqSmoke:        "weapon_smokegrenade",
	common.EqHE:           "weapon_hegrenade",
	common.EqMolotov:      "weapon_molotov",
	common.EqIncendiary:   "weapon_incgrenade",
	common.EqDecoy:        "weapon_decoy",
	common.EqBomb:         "weapon_c4",
}

// ---------------------------------------------------------------------------
// Nil-safe helpers
// ---------------------------------------------------------------------------

func ptrStr(s string) *string     { return &s }
func ptrInt(v int) *int           { return &v }
func ptrUint64(v uint64) *uint64  { return &v }
func ptrFloat(v float64) *float64 { return &v }
func ptrBool(v bool) *bool        { return &v }

func playerName(p *common.Player) *string {
	if p == nil {
		return nil
	}
	return ptrStr(p.Name)
}

func playerSteamID(p *common.Player) *uint64 {
	if p == nil || p.SteamID64 == 0 {
		return nil
	}
	return ptrUint64(p.SteamID64)
}

func playerUserID(p *common.Player) *int {
	if p == nil {
		return nil
	}
	return ptrInt(p.UserID)
}

func playerPos(p *common.Player) (x, y, z *float64) {
	if p == nil || p.PlayerPawnEntity() == nil {
		return nil, nil, nil
	}
	pos := p.Position()
	return ptrFloat(pos.X), ptrFloat(pos.Y), ptrFloat(pos.Z)
}

func playerYaw(p *common.Player) *float64 {
	if p == nil || p.PlayerPawnEntity() == nil {
		return nil
	}
	return ptrFloat(float64(p.ViewDirectionX()))
}

func playerEntityID(p *common.Player) *int {
	if p == nil || p.EntityID <= 0 {
		return nil
	}
	return ptrInt(p.EntityID)
}

func weaponStr(eq *common.Equipment) *string {
	if eq == nil {
		return nil
	}
	if name, ok := eqTypeWeaponName[eq.Type]; ok {
		return ptrStr(name)
	}
	raw := strings.ToLower(strings.TrimSpace(eq.String()))
	if raw == "" {
		return nil
	}
	if strings.HasPrefix(raw, "weapon_") {
		return ptrStr(raw)
	}
	raw = strings.ReplaceAll(raw, "-", "")
	raw = strings.ReplaceAll(raw, " ", "_")
	return ptrStr("weapon_" + raw)
}

// CS2 econ attribute definition indices (scripts/items/items_game.txt).
const (
	attrPaintKit = 6
	attrSeed     = 7
	attrWear     = 8
)

type weaponSkin struct {
	paintKit   *int
	paintSeed  *int
	paintWear  *float64
	statTrak   *int
	customName *string
}

func weaponSkinFromEquipment(eq *common.Equipment) weaponSkin {
	if eq == nil || eq.Entity == nil {
		return weaponSkin{}
	}
	return weaponSkinFromEntity(eq.Entity)
}

func propInt(v st.PropertyValue) (int, bool) {
	switch x := v.Any.(type) {
	case int:
		return x, true
	case int32:
		return int(x), true
	case int64:
		return int(x), true
	case uint32:
		return int(x), true
	case uint64:
		return int(x), true
	case float32:
		return int(x), true
	case float64:
		return int(x), true
	default:
		return 0, false
	}
}

func propFloat64(v st.PropertyValue) (float64, bool) {
	switch x := v.Any.(type) {
	case float32:
		return float64(x), true
	case float64:
		return x, true
	case int:
		return float64(x), true
	case int32:
		// Raw econ attributes store float bits in uint32/int32.
		return float64(math.Float32frombits(uint32(x))), true
	case uint32:
		return float64(math.Float32frombits(x)), true
	case int64:
		return float64(math.Float32frombits(uint32(x))), true
	default:
		return 0, false
	}
}

func weaponSkinFromEntity(ent st.Entity) weaponSkin {
	if ent == nil {
		return weaponSkin{}
	}
	var s weaponSkin

	if v, ok := ent.PropertyValue("m_nFallbackPaintKit"); ok && v.Any != nil {
		if pk, ok := propInt(v); ok && pk > 0 {
			s.paintKit = ptrInt(pk)
		}
	}
	if v, ok := ent.PropertyValue("m_nFallbackSeed"); ok && v.Any != nil {
		if seed, ok := propInt(v); ok && seed > 0 {
			s.paintSeed = ptrInt(seed)
		}
	}
	if v, ok := ent.PropertyValue("m_flFallbackWear"); ok && v.Any != nil {
		if wear, ok := propFloat64(v); ok && wear > 0 && wear <= 1.0001 {
			s.paintWear = &wear
		}
	}
	if v, ok := ent.PropertyValue("m_nFallbackStatTrak"); ok && v.Any != nil {
		if stVal, ok := propInt(v); ok && stVal >= 0 {
			// Valve uses -1 for non-StatTrak; ≥0 is the kill counter.
			s.statTrak = ptrInt(stVal)
		}
	}
	if v, ok := ent.PropertyValue("m_AttributeManager.m_Item.m_szCustomName"); ok && v.Any != nil {
		name := strings.TrimSpace(fmt.Sprint(v.Any))
		if name != "" && name != "<nil>" {
			s.customName = ptrStr(name)
		}
	}

	// CS2 demos expose skin attrs as m_Attributes.NNNN.* (not Fallback* / NetworkedDynamic*).
	// Also try the longer NetworkedDynamicAttributesForDemos path for older dumps.
	prefixes := []string{
		"m_Attributes.",
		"m_AttributeManager.m_Item.m_NetworkedDynamicAttributesForDemos.m_Attributes.",
	}
	for _, attrPrefix := range prefixes {
		for i := 0; i < 32; i++ {
			idxKey := fmt.Sprintf("%s%04d.m_iAttributeDefinitionIndex", attrPrefix, i)
			valKey := fmt.Sprintf("%s%04d.m_iRawValue32", attrPrefix, i)
			// Older listings sometimes use 3-digit indices.
			if attrPrefix != "m_Attributes." {
				idxKey = fmt.Sprintf("%s%03d.m_iAttributeDefinitionIndex", attrPrefix, i)
				valKey = fmt.Sprintf("%s%03d.m_iRawValue32", attrPrefix, i)
			}
			defProp, ok := ent.PropertyValue(idxKey)
			if !ok || defProp.Any == nil {
				continue
			}
			rawProp, ok := ent.PropertyValue(valKey)
			if !ok || rawProp.Any == nil {
				continue
			}
			def, ok := propInt(defProp)
			if !ok || def == 0 {
				continue
			}
			switch def {
			case attrPaintKit:
				if s.paintKit == nil {
					if f, ok := propFloat64(rawProp); ok {
						pk := int(math.Round(f))
						if pk > 0 {
							s.paintKit = ptrInt(pk)
						}
					} else if pk, ok := propInt(rawProp); ok && pk > 0 {
						s.paintKit = ptrInt(pk)
					}
				}
			case attrSeed:
				if s.paintSeed == nil {
					if f, ok := propFloat64(rawProp); ok {
						seed := int(math.Round(f))
						if seed > 0 {
							s.paintSeed = ptrInt(seed)
						}
					} else if seed, ok := propInt(rawProp); ok && seed > 0 {
						s.paintSeed = ptrInt(seed)
					}
				}
			case attrWear:
				if s.paintWear == nil {
					if wear, ok := propFloat64(rawProp); ok && wear > 0 && wear <= 1.0001 {
						s.paintWear = &wear
					}
				}
			}
		}
		if s.paintKit != nil {
			break
		}
	}
	return s
}

func weaponStrFromRaw(raw string) *string {
	s := strings.ToLower(strings.TrimSpace(raw))
	if s == "" {
		return nil
	}
	if strings.HasPrefix(s, "weapon_") {
		return ptrStr(s)
	}
	s = strings.ReplaceAll(s, "-", "")
	s = strings.ReplaceAll(s, " ", "_")
	return ptrStr("weapon_" + s)
}

func teamStr(t common.Team) string {
	switch t {
	case common.TeamTerrorists:
		return "Terrorist"
	case common.TeamCounterTerrorists:
		return "CounterTerrorist"
	default:
		return "Spectator"
	}
}

func siteLabel(site events.Bombsite) *string {
	if site == 0 {
		return nil
	}
	s := string(site)
	return &s
}

func eqTypeLabel(t common.EquipmentType) string {
	if name, ok := eqTypeWeaponName[t]; ok {
		return name
	}
	return "unknown"
}

func isEarlyRoundFire(fireTick int, roundStarts []int) bool {
	if len(roundStarts) == 0 {
		return false
	}
	roundStart := roundStarts[0]
	for _, rs := range roundStarts {
		if rs <= fireTick {
			roundStart = rs
		} else {
			break
		}
	}
	return fireTick-roundStart <= 640
}

func countAlive(players []*common.Player, team common.Team) int {
	n := 0
	for _, p := range players {
		if p != nil && p.Team == team && p.IsAlive() {
			n++
		}
	}
	return n
}

// collectSpottedEnemies returns living enemies that observer.HasSpotted(enemy): SteamID64s
// (humans only) and UserIDs (bots included). Uses demoinfocs m_bSpottedByMask helpers — not FOV.
// Empty slices (not nil) keep JSON as [].
func collectSpottedEnemies(observer *common.Player, players []*common.Player) ([]uint64, []int) {
	steamIDs := make([]uint64, 0, 4)
	userIDs := make([]int, 0, 4)
	if observer == nil {
		return steamIDs, userIDs
	}
	for _, other := range players {
		if other == nil || other == observer || !other.IsAlive() {
			continue
		}
		// Same team (or spectator) is never an RT "enemy" target.
		if other.Team == observer.Team || other.Team == common.TeamSpectators {
			continue
		}
		if observer.HasSpotted(other) {
			userIDs = append(userIDs, other.UserID)
			if other.SteamID64 != 0 {
				steamIDs = append(steamIDs, other.SteamID64)
			}
		}
	}
	sort.Slice(steamIDs, func(i, j int) bool { return steamIDs[i] < steamIDs[j] })
	sort.Ints(userIDs)
	return steamIDs, userIDs
}

func propFloat(v any) (float64, bool) {
	switch x := v.(type) {
	case float32:
		return float64(x), true
	case float64:
		return x, true
	case int32:
		return float64(x), true
	case uint32:
		return float64(x), true
	case int64:
		return float64(x), true
	case uint64:
		return float64(x), true
	case int:
		return float64(x), true
	}
	return 0, false
}

type hookedWeapon struct {
	entity    st.Entity
	className string
}

// Grenades emit WeaponFire on projectile creation, so their m_fLastShotTime is not tracked.
var grenadeClassMarkers = []string{"Grenade", "Flashbang", "Molotov", "Incendiary", "Decoy"}

func isShotTrackedWeaponClass(sc st.ServerClass) bool {
	var hasShotTime, hasItemIndex bool
	for _, prop := range sc.PropertyEntries() {
		switch prop {
		case "m_fLastShotTime":
			hasShotTime = true
		case "m_iItemDefinitionIndex":
			hasItemIndex = true
		}
	}
	if !hasShotTime || !hasItemIndex {
		return false
	}
	for _, marker := range grenadeClassMarkers {
		if strings.Contains(sc.Name(), marker) {
			return false
		}
	}
	return true
}

// Server classes whose name does not reduce to the weapon_ name by stripping the prefix.
var weaponClassNames = map[string]string{
	"CWeaponUSPSilencer":  "weapon_usp_silencer",
	"CWeaponM4A1Silencer": "weapon_m4a1_silencer",
	"CWeaponM4A1":         "weapon_m4a1",
	"CWeaponCZ75a":        "weapon_cz75a",
	"CWeaponElite":        "weapon_elite",
	"CWeaponGalilAR":      "weapon_galilar",
	"CWeaponMP5SD":        "weapon_mp5sd",
	"CWeaponRevolver":     "weapon_revolver",
	"CWeaponTaser":        "weapon_taser",
	"CDEagle":             "weapon_deagle",
	"CAK47":               "weapon_ak47",
	"CKnife":              "weapon_knife",
	"CC4":                 "weapon_c4",
}

// hookedWeaponName prefers the item definition index (set shortly after creation) and falls
// back to the server class name.
func hookedWeaponName(ent st.Entity, className string) string {
	if v, ok := ent.PropertyValue("m_iItemDefinitionIndex"); ok && v.Any != nil {
		if name, ok := eqTypeWeaponName[common.EquipmentIndexMapping[v.UInt64()]]; ok {
			return name
		}
	}
	if name, ok := weaponClassNames[className]; ok {
		return name
	}
	trimmed := strings.TrimPrefix(strings.TrimPrefix(className, "CWeapon"), "C")
	return "weapon_" + strings.ToLower(trimmed)
}

func activeWeaponEntityID(pl *common.Player) (int, bool) {
	pawn := pl.PlayerPawnEntity()
	if pawn == nil {
		return 0, false
	}
	h, ok := pawn.PropertyValue("m_pWeaponServices.m_hActiveWeapon")
	if !ok || h.Any == nil {
		return 0, false
	}
	return int(h.UInt64() & constants.EntityHandleIndexMaskSource2), true
}

func activeHookedWeaponName(pl *common.Player, hooked map[int]hookedWeapon) (string, bool) {
	id, ok := activeWeaponEntityID(pl)
	if !ok {
		return "", false
	}
	hw, ok := hooked[id]
	if !ok {
		return "", false
	}
	return hookedWeaponName(hw.entity, hw.className), true
}

// hookedWeaponShooter resolves who fired: m_hOwnerEntity when networked, otherwise the player
// holding the weapon as active (the owner handle is absent on e.g. the recording player's AWP).
func hookedWeaponShooter(playing []*common.Player, ent st.Entity, byPawnHandle func(uint64) *common.Player) *common.Player {
	if v, ok := ent.PropertyValue("m_hOwnerEntity"); ok && v.Any != nil {
		if shooter := byPawnHandle(v.Handle()); shooter != nil {
			return shooter
		}
	}
	for _, pl := range playing {
		if pl == nil {
			continue
		}
		if id, ok := activeWeaponEntityID(pl); ok && id == ent.ID() {
			return pl
		}
	}
	return nil
}

func roundIndexAt(tick int, roundStarts []int) int {
	idx := 0
	for i, rs := range roundStarts {
		if rs <= tick {
			idx = i + 1
		} else {
			break
		}
	}
	if idx == 0 {
		return 1
	}
	return idx
}

// ---------------------------------------------------------------------------
// Mutable stats for behavioral profiling
// ---------------------------------------------------------------------------

type behavioralStats struct {
	PlayerName                string
	Team                      string
	Kills, Deaths             int
	HeadshotKills             int
	DamageGiven               int
	ShotsFired, HitsGiven     int
	EarlyRoundShots           int
	FlashCount                int
	FlashDurationGivenSeconds float64
	HeGrenadeDamage           int
	BombPlants, BombDefuses   int
}

// ---------------------------------------------------------------------------
// Main
// ---------------------------------------------------------------------------

func main() {
	demoPath := flag.String("demo", "", "Path to .dem file")
	outDir := flag.String("output", ".", "Output directory for JSON")
	flag.Parse()

	if *demoPath == "" {
		log.Fatal("Usage: mysz-demo-parser -demo <path> [-output <dir>]")
	}

	f, err := os.Open(*demoPath)
	if err != nil {
		log.Fatalf("Cannot open demo: %v", err)
	}
	defer f.Close()

	p := demoinfocs.NewParser(f)
	defer p.Close()

	// Collectors
	var (
		weaponFires            []WeaponFireEvent
		combatEvents           []CombatEvent
		stateSamples           []PlayerStateSample
		utilityEvents          []UtilityEvent
		objectiveEvents        []ObjectiveEvent
		grenadeEvents          []GrenadeEvent
		economySnaps           []EconomySnapshot
		roundStartTicks        []int
		roundEndEvents         []RoundEndEvent
		mapName                string
		capturedServerName     string
		gameTypeVal            *int
		gameModeVal            *int
		lastSampledTick        = -1
		roundCounter           = 0
		announceMatchStartTick *int
		warmupEndTick          *int
		hasMatchStartedTick    *int
		matchStartEventTick    *int
		gameStartTickFromRules *int
	)

	captureGameModeCvars := func(cvars map[string]string) {
		if cvars == nil {
			return
		}
		if v, ok := cvars["game_type"]; ok {
			if n, err := parseIntLoose(v); err == nil {
				gameTypeVal = ptrInt(n)
			}
		}
		if v, ok := cvars["game_mode"]; ok {
			if n, err := parseIntLoose(v); err == nil {
				gameModeVal = ptrInt(n)
			}
		}
	}

	const sampleStride = 4

	tick := func() int {
		return p.GameState().IngameTick()
	}

	hookedWeapons := map[int]hookedWeapon{}

	// Player registry keyed by UserID so bots (SteamID64 == 0) are kept apart.
	playersByUID := map[int]*DemoPlayer{}
	var playerOrder []int
	observePlayer := func(pl *common.Player) {
		if pl == nil || pl.Name == "" {
			return
		}
		dp, ok := playersByUID[pl.UserID]
		if !ok {
			dp = &DemoPlayer{}
			playersByUID[pl.UserID] = dp
			playerOrder = append(playerOrder, pl.UserID)
		}
		dp.Name = pl.Name
		dp.UserId = ptrInt(pl.UserID)
		dp.IsBot = pl.IsBot
		if sid := playerSteamID(pl); sid != nil {
			dp.SteamId = sid
		}
		if eid := playerEntityID(pl); eid != nil {
			dp.EntityId = eid
		}
		if pl.Team == common.TeamTerrorists || pl.Team == common.TeamCounterTerrorists || dp.Team == "" {
			dp.Team = teamStr(pl.Team)
		}
	}

	// Game start from gamerules (m_flGameStartTime, server seconds) mapped to demo ticks via a
	// controller's m_nTickBase. Covers demos recorded after the match already went live, where
	// no warmup-end / match-start event fires after the initial state sync at tick 0.
	tryResolveGameStartFromRules := func(t int, tickRate float64) {
		if gameStartTickFromRules != nil || t <= 0 {
			return
		}
		gs := p.GameState()
		rules := gs.Rules().Entity()
		if rules == nil {
			return
		}
		startVal, ok := rules.PropertyValue("m_pGameRules.m_flGameStartTime")
		if !ok {
			return
		}
		startSec, ok := propFloat(startVal.Any)
		if !ok || startSec <= 0 {
			return
		}
		for _, pl := range gs.Participants().All() {
			if pl == nil || pl.Entity == nil {
				continue
			}
			tbVal, ok := pl.Entity.PropertyValue("m_nTickBase")
			if !ok {
				continue
			}
			tb, ok := propFloat(tbVal.Any)
			if !ok || tb <= 0 {
				continue
			}
			serverOffset := int(tb) - t
			gameStartServerTick := int(math.Round(startSec * tickRate))
			gameStartTickFromRules = ptrInt(gameStartServerTick - serverOffset)
			return
		}
	}

	// ---- Map name from server info ----
	p.RegisterNetMessageHandler(func(m *msg.CSVCMsg_ServerInfo) {
		if n := m.GetMapName(); n != "" {
			mapName = n
		}
		if s := m.GetGameDir(); s != "" && capturedServerName == "" {
			capturedServerName = s
		}
	})

	// ---- Valve game_type / game_mode (Wingman = 0/2, Competitive = 0/1, …) ----
	p.RegisterEventHandler(func(e events.ConVarsUpdated) {
		captureGameModeCvars(e.UpdatedConVars)
	})

	// ---- Player state sampling (every sampleStride ticks) ----
	// CS2 Source 2 demos do not expose a velocity vector on the player entity.
	// We compute velocity from position deltas between consecutive samples.
	type posKey struct{ userID int }
	prevPos := map[posKey][3]float64{}
	prevTick := map[posKey]int{}
	tickRateForVel := 64.0

	p.RegisterEventHandler(func(events.FrameDone) {
		t := tick()
		// Sample on the first frame of every stride bucket: frames can skip the exact multiple of the stride.
		if t <= 0 || t == lastSampledTick ||
			(lastSampledTick >= 0 && t/sampleStride == lastSampledTick/sampleStride) {
			return
		}
		lastSampledTick = t

		if tr := p.TickRate(); tr > 0 {
			tickRateForVel = tr
		}
		tryResolveGameStartFromRules(t, tickRateForVel)

		gs := p.GameState()
		for _, player := range gs.Participants().All() {
			observePlayer(player)
		}
		for _, player := range gs.Participants().Playing() {
			if player == nil || !player.IsAlive() {
				continue
			}
			pos := player.Position()
			pitchF := float64(player.ViewDirectionY())
			yawF := float64(player.ViewDirectionX())

			key := posKey{player.UserID}
			var vx, vy, vz float64
			if prev, ok := prevPos[key]; ok {
				dt := float64(t-prevTick[key]) / tickRateForVel
				if dt > 0 {
					vx = (pos.X - prev[0]) / dt
					vy = (pos.Y - prev[1]) / dt
					vz = (pos.Z - prev[2]) / dt
				}
			}
			prevPos[key] = [3]float64{pos.X, pos.Y, pos.Z}
			prevTick[key] = t

			ducking := player.IsDucking()
			walking := player.IsWalking()
			airborne := player.IsAirborne()
			scoped := player.IsScoped()
			zoomLevel := 0
			if aw := player.ActiveWeapon(); aw != nil {
				zoomLevel = int(aw.ZoomLevel())
			}
			flashDur := float64(player.FlashDuration)
			blind := player.IsBlinded()
			hp := player.Health()
			armor := player.Armor()
			money := player.Money()
			eqVal := player.EquipmentValueCurrent()
			alive := player.IsAlive()
			side := teamStr(player.Team)

			var activeWpn *string
			if aw := player.ActiveWeapon(); aw != nil {
				activeWpn = weaponStr(aw)
			}
			if activeWpn == nil || *activeWpn == "weapon_unknown" {
				if name, ok := activeHookedWeaponName(player, hookedWeapons); ok {
					activeWpn = ptrStr(name)
				}
			}

			spottedIds, spottedUserIds := collectSpottedEnemies(player, gs.Participants().Playing())
			hasSpotted := len(spottedUserIds) > 0

			stateSamples = append(stateSamples, PlayerStateSample{
				Tick:                   ptrInt(t),
				PlayerName:             ptrStr(player.Name),
				SteamId:                playerSteamID(player),
				UserId:                 playerUserID(player),
				EntityId:               playerEntityID(player),
				SpottedEnemyUserIds:    spottedUserIds,
				X:                      ptrFloat(pos.X),
				Y:                      ptrFloat(pos.Y),
				Z:                      ptrFloat(pos.Z),
				Pitch:                  ptrFloat(pitchF),
				Yaw:                    ptrFloat(yawF),
				VelocityX:              ptrFloat(vx),
				VelocityY:              ptrFloat(vy),
				IsDucking:              ptrBool(ducking),
				IsWalking:              ptrBool(walking),
				VelocityZ:              ptrFloat(vz),
				IsAirborne:             ptrBool(airborne),
				IsScoped:               ptrBool(scoped),
				ZoomLevel:              ptrInt(zoomLevel),
				FlashDurationRemaining: ptrFloat(flashDur),
				IsBlind:                ptrBool(blind),
				Health:                 ptrInt(hp),
				Armor:                  ptrInt(armor),
				Money:                  ptrInt(money),
				EquipmentValue:         ptrInt(eqVal),
				ActiveWeapon:           activeWpn,
				IsAlive:                ptrBool(alive),
				TeamSide:               ptrStr(side),
				SpottedEnemySteamIds:   spottedIds,
				HasSpottedAnyEnemy:     ptrBool(hasSpotted),
			})
		}
	})

	// ---- Weapon fire ----
	p.RegisterEventHandler(func(e events.WeaponFire) {
		observePlayer(e.Shooter)
		fx, fy, fz := playerPos(e.Shooter)
		skin := weaponSkinFromEquipment(e.Weapon)
		weaponFires = append(weaponFires, WeaponFireEvent{
			Tick:       ptrInt(tick()),
			PlayerName: playerName(e.Shooter),
			SteamId:    playerSteamID(e.Shooter),
			Weapon:     weaponStr(e.Weapon),
			UserId:     playerUserID(e.Shooter),
			EntityId:   playerEntityID(e.Shooter),
			X:          fx,
			Y:          fy,
			Z:          fz,
			Yaw:        playerYaw(e.Shooter),
			PaintKit:   skin.paintKit,
			PaintSeed:  skin.paintSeed,
			PaintWear:  skin.paintWear,
			StatTrak:   skin.statTrak,
			CustomName: skin.customName,
		})
	})

	// ---- Weapon fire for weapon entities demoinfocs did not bind ----
	// demoinfocs v5.2 binds a weapon entity only if m_iItemDefinitionIndex is already set on
	// creation; weapons bought in freeze time arrive without it, stay UNKNOWN and never emit
	// WeaponFire. Watch m_fLastShotTime on those entities ourselves (same trigger the library uses).
	p.RegisterEventHandler(func(events.DataTablesParsed) {
		for _, sc := range p.ServerClasses().All() {
			if !isShotTrackedWeaponClass(sc) {
				continue
			}
			className := sc.Name()
			sc.OnEntityCreated(func(ent st.Entity) {
				id := ent.ID()
				hookedWeapons[id] = hookedWeapon{entity: ent, className: className}
				ent.OnDestroy(func() {
					if hw, ok := hookedWeapons[id]; ok && hw.entity == ent {
						delete(hookedWeapons, id)
					}
				})
				ent.Property("m_fLastShotTime").OnUpdate(func(val st.PropertyValue) {
					if val.Any == nil || val.Float() <= 0 {
						return
					}
					if eq, ok := p.GameState().Weapons()[id]; ok && eq.Entity == ent {
						return // bound by demoinfocs, which dispatches WeaponFire itself
					}
					shooter := hookedWeaponShooter(p.GameState().Participants().Playing(), ent, func(h uint64) *common.Player {
						return p.GameState().Participants().FindByPawnHandle(h)
					})
					if shooter == nil {
						return
					}
					observePlayer(shooter)
					hx, hy, hz := playerPos(shooter)
					skin := weaponSkinFromEntity(ent)
					weaponFires = append(weaponFires, WeaponFireEvent{
						Tick:       ptrInt(tick()),
						PlayerName: playerName(shooter),
						SteamId:    playerSteamID(shooter),
						Weapon:     ptrStr(hookedWeaponName(ent, className)),
						UserId:     playerUserID(shooter),
						EntityId:   playerEntityID(shooter),
						Source:     "entity_hook",
						X:          hx,
						Y:          hy,
						Z:          hz,
						Yaw:        playerYaw(shooter),
						PaintKit:   skin.paintKit,
						PaintSeed:  skin.paintSeed,
						PaintWear:  skin.paintWear,
						StatTrak:   skin.statTrak,
						CustomName: skin.customName,
					})
				})
			})
		}
	})

	// ---- Player hurt ----
	p.RegisterEventHandler(func(e events.PlayerHurt) {
		t := tick()
		hg := int(e.HitGroup)
		dmg := e.HealthDamage

		var wpn *string
		if e.Weapon != nil {
			wpn = weaponStr(e.Weapon)
		}
		skin := weaponSkinFromEquipment(e.Weapon)
		hax, hay, haz := playerPos(e.Attacker)
		hvx, hvy, hvz := playerPos(e.Player)

		combatEvents = append(combatEvents, CombatEvent{
			EventType:       "player_hurt",
			Tick:            ptrInt(t),
			AttackerName:    playerName(e.Attacker),
			AttackerSteamId: playerSteamID(e.Attacker),
			VictimName:      playerName(e.Player),
			VictimSteamId:   playerSteamID(e.Player),
			HitGroup:        ptrInt(hg),
			Damage:          ptrInt(dmg),
			Weapon:          wpn,
			AttackerUserId:  playerUserID(e.Attacker),
			VictimUserId:    playerUserID(e.Player),
			AttackerX:       hax,
			AttackerY:       hay,
			AttackerZ:       haz,
			VictimX:         hvx,
			VictimY:         hvy,
			VictimZ:         hvz,
			PaintKit:        skin.paintKit,
			PaintSeed:       skin.paintSeed,
			PaintWear:       skin.paintWear,
			StatTrak:        skin.statTrak,
			CustomName:      skin.customName,
		})

		if wpn != nil && *wpn == "weapon_hegrenade" && dmg > 0 {
			utilityEvents = append(utilityEvents, UtilityEvent{
				EventType:      "he_damage",
				Tick:           ptrInt(t),
				ThrowerName:    playerName(e.Attacker),
				ThrowerSteamId: playerSteamID(e.Attacker),
				VictimName:     playerName(e.Player),
				VictimSteamId:  playerSteamID(e.Player),
				Weapon:         wpn,
				Damage:         ptrInt(dmg),
				ThrowerUserId:  playerUserID(e.Attacker),
				VictimUserId:   playerUserID(e.Player),
			})
		}
	})

	// ---- Kill ----
	p.RegisterEventHandler(func(e events.Kill) {
		t := tick()
		hs := e.IsHeadshot
		pen := e.PenetratedObjects
		wb := pen > 0
		ns := e.NoScope
		ts := e.ThroughSmoke
		ab := e.AttackerBlind
		hgVal := 0
		if hs {
			hgVal = 1
		}
		kax, kay, kaz := playerPos(e.Killer)
		kvx, kvy, kvz := playerPos(e.Victim)
		var assistedFlash *bool
		if e.Assister != nil {
			assistedFlash = ptrBool(e.AssistedFlash)
		}

		skin := weaponSkinFromEquipment(e.Weapon)
		combatEvents = append(combatEvents, CombatEvent{
			EventType:         "player_death",
			Tick:              ptrInt(t),
			AttackerName:      playerName(e.Killer),
			AttackerSteamId:   playerSteamID(e.Killer),
			VictimName:        playerName(e.Victim),
			VictimSteamId:     playerSteamID(e.Victim),
			HitGroup:          ptrInt(hgVal),
			Weapon:            weaponStr(e.Weapon),
			PenetratedObjects: ptrInt(pen),
			IsHeadshot:        ptrBool(hs),
			IsWallbang:        ptrBool(wb),
			IsNoScope:         ptrBool(ns),
			IsThroughSmoke:    ptrBool(ts),
			AttackerBlind:     ptrBool(ab),
			AttackerUserId:    playerUserID(e.Killer),
			VictimUserId:      playerUserID(e.Victim),
			PaintKit:          skin.paintKit,
			PaintSeed:         skin.paintSeed,
			PaintWear:         skin.paintWear,
			StatTrak:          skin.statTrak,
			CustomName:        skin.customName,
			AttackerX:         kax,
			AttackerY:         kay,
			AttackerZ:         kaz,
			VictimX:           kvx,
			VictimY:           kvy,
			VictimZ:           kvz,
			AssisterName:      playerName(e.Assister),
			AssisterSteamId:   playerSteamID(e.Assister),
			AssisterUserId:    playerUserID(e.Assister),
			AssistedFlash:     assistedFlash,
		})
	})

	// ---- Round start ----
	p.RegisterEventHandler(func(events.RoundStart) {
		t := tick()
		roundStartTicks = append(roundStartTicks, t)
		roundCounter++
	})

	// ---- Match start / end of warmup (exclude warmup fires from sync) ----
	// Tick 0 is the initial state sync: MatchStartedChanged false→true there only means
	// "already live when recording began", so only transitions at tick > 0 count as events.
	p.RegisterEventHandler(func(events.AnnouncementMatchStarted) {
		if t := tick(); t > 0 && announceMatchStartTick == nil {
			announceMatchStartTick = ptrInt(t)
		}
	})
	p.RegisterEventHandler(func(events.MatchStart) {
		if t := tick(); t > 0 && matchStartEventTick == nil {
			matchStartEventTick = ptrInt(t)
		}
	})
	p.RegisterEventHandler(func(e events.IsWarmupPeriodChanged) {
		if t := tick(); t > 0 && e.OldIsWarmupPeriod && !e.NewIsWarmupPeriod && warmupEndTick == nil {
			warmupEndTick = ptrInt(t)
		}
	})
	p.RegisterEventHandler(func(e events.MatchStartedChanged) {
		if t := tick(); t > 0 && !e.OldIsStarted && e.NewIsStarted && hasMatchStartedTick == nil {
			hasMatchStartedTick = ptrInt(t)
		}
	})

	// ---- Round end ----
	p.RegisterEventHandler(func(e events.RoundEnd) {
		t := tick()
		gs := p.GameState()
		playing := gs.Participants().Playing()
		roundEndEvents = append(roundEndEvents, RoundEndEvent{
			Tick:       t,
			RoundIndex: roundCounter,
			Winner:     teamStr(e.Winner),
			Reason:     int(e.Reason),
			CTAlive:    countAlive(playing, common.TeamCounterTerrorists),
			TAlive:     countAlive(playing, common.TeamTerrorists),
		})
	})

	// ---- Economy snapshot at freeze time end ----
	p.RegisterEventHandler(func(events.RoundFreezetimeEnd) {
		t := tick()
		gs := p.GameState()
		var entries []PlayerEconomyEntry
		for _, player := range gs.Participants().Playing() {
			if player == nil {
				continue
			}
			entries = append(entries, PlayerEconomyEntry{
				PlayerName:     player.Name,
				SteamId:        player.SteamID64,
				UserId:         player.UserID,
				Team:           teamStr(player.Team),
				Money:          player.Money(),
				EquipmentValue: player.EquipmentValueFreezeTimeEnd(),
				Rank:            safeInt(player.Rank),
				RankType:        safeInt(player.RankType),
				CompetitiveWins: safeInt(player.CompetitiveWins),
			})
		}
		economySnaps = append(economySnaps, EconomySnapshot{
			Tick:          t,
			RoundIndex:    roundCounter,
			PlayerEconomy: entries,
		})
	})

	// ---- Flash (PlayerFlashed) ----
	p.RegisterEventHandler(func(e events.PlayerFlashed) {
		t := tick()
		var dur float64
		if e.Player != nil {
			dur = float64(e.Player.FlashDuration)
		}
		utilityEvents = append(utilityEvents, UtilityEvent{
			EventType:             "flash_effect",
			Tick:                  ptrInt(t),
			ThrowerName:           playerName(e.Attacker),
			ThrowerSteamId:        playerSteamID(e.Attacker),
			VictimName:            playerName(e.Player),
			VictimSteamId:         playerSteamID(e.Player),
			Weapon:                ptrStr("weapon_flashbang"),
			EffectDurationSeconds: ptrFloat(dur),
			ThrowerUserId:         playerUserID(e.Attacker),
			VictimUserId:          playerUserID(e.Player),
		})
	})

	// ---- Bomb events ----
	p.RegisterEventHandler(func(e events.BombPlantBegin) {
		objectiveEvents = append(objectiveEvents, ObjectiveEvent{
			EventType:     "bomb_begin_plant",
			Tick:          ptrInt(tick()),
			PlayerName:    playerName(e.Player),
			PlayerSteamId: playerSteamID(e.Player),
			PlayerUserId:  playerUserID(e.Player),
		})
	})

	p.RegisterEventHandler(func(e events.BombPlanted) {
		objectiveEvents = append(objectiveEvents, ObjectiveEvent{
			EventType:     "bomb_planted",
			Tick:          ptrInt(tick()),
			PlayerName:    playerName(e.Player),
			PlayerSteamId: playerSteamID(e.Player),
			PlayerUserId:  playerUserID(e.Player),
			Site:          siteLabel(e.Site),
		})
	})

	p.RegisterEventHandler(func(e events.BombDefuseStart) {
		kit := e.HasKit
		objectiveEvents = append(objectiveEvents, ObjectiveEvent{
			EventType:     "bomb_begin_defuse",
			Tick:          ptrInt(tick()),
			PlayerName:    playerName(e.Player),
			PlayerSteamId: playerSteamID(e.Player),
			PlayerUserId:  playerUserID(e.Player),
			HasKit:        ptrBool(kit),
		})
	})

	p.RegisterEventHandler(func(e events.BombDefuseAborted) {
		objectiveEvents = append(objectiveEvents, ObjectiveEvent{
			EventType:     "bomb_abort_defuse",
			Tick:          ptrInt(tick()),
			PlayerName:    playerName(e.Player),
			PlayerSteamId: playerSteamID(e.Player),
			PlayerUserId:  playerUserID(e.Player),
		})
	})

	p.RegisterEventHandler(func(e events.BombDefused) {
		objectiveEvents = append(objectiveEvents, ObjectiveEvent{
			EventType:     "bomb_defused",
			Tick:          ptrInt(tick()),
			PlayerName:    playerName(e.Player),
			PlayerSteamId: playerSteamID(e.Player),
			PlayerUserId:  playerUserID(e.Player),
			Site:          siteLabel(e.Site),
		})
	})

	p.RegisterEventHandler(func(e events.BombExplode) {
		objectiveEvents = append(objectiveEvents, ObjectiveEvent{
			EventType:     "bomb_exploded",
			Tick:          ptrInt(tick()),
			PlayerName:    playerName(e.Player),
			PlayerSteamId: playerSteamID(e.Player),
			PlayerUserId:  playerUserID(e.Player),
			Site:          siteLabel(e.Site),
		})
	})

	// ---- Grenade events ----
	// Densified flight samples (demoinfocs Trajectory only records throw/bounce/destroy).
	flightSamples := map[int64][]TrajectorySample{}
	lastFlightSampleTick := map[int64]int{}
	const grenadeSampleStride = 4

	isValidNadePos := func(x, y, z float64) bool {
		// Origin / unset entity positions show up as (0,0,0) on some CS2 projectiles — skip noise.
		return math.Abs(x)+math.Abs(y)+math.Abs(z) > 1
	}

	appendFlightSample := func(proj *common.GrenadeProjectile) {
		if proj == nil || proj.Entity == nil {
			return
		}
		t := tick()
		id := proj.UniqueID()
		if prev, ok := lastFlightSampleTick[id]; ok && t-prev < grenadeSampleStride {
			return
		}
		pos := proj.Position()
		if !isValidNadePos(pos.X, pos.Y, pos.Z) {
			return
		}
		lastFlightSampleTick[id] = t
		flightSamples[id] = append(flightSamples[id], TrajectorySample{
			Tick: t, X: pos.X, Y: pos.Y, Z: pos.Z,
		})
	}

	mergeGrenadeTrajectory := func(proj *common.GrenadeProjectile) []TrajectorySample {
		byTick := map[int]TrajectorySample{}
		order := make([]int, 0, len(proj.Trajectory)+8)
		add := func(s TrajectorySample) {
			if !isValidNadePos(s.X, s.Y, s.Z) {
				return
			}
			if _, exists := byTick[s.Tick]; exists {
				byTick[s.Tick] = s
				return
			}
			byTick[s.Tick] = s
			order = append(order, s.Tick)
		}
		for _, pt := range proj.Trajectory {
			add(TrajectorySample{
				Tick: pt.Tick,
				X:    pt.Position.X,
				Y:    pt.Position.Y,
				Z:    pt.Position.Z,
			})
		}
		for _, s := range flightSamples[proj.UniqueID()] {
			add(s)
		}
		sort.Ints(order)
		out := make([]TrajectorySample, 0, len(order))
		for _, t := range order {
			out = append(out, byTick[t])
		}
		delete(flightSamples, proj.UniqueID())
		delete(lastFlightSampleTick, proj.UniqueID())
		return out
	}

	p.RegisterEventHandler(func(events.FrameDone) {
		for _, proj := range p.GameState().GrenadeProjectiles() {
			appendFlightSample(proj)
		}
	})

	p.RegisterEventHandler(func(e events.GrenadeProjectileThrow) {
		proj := e.Projectile
		if proj == nil {
			return
		}
		pos := proj.Position()
		var throwerName *string
		var throwerSteam *uint64
		if proj.Thrower != nil {
			throwerName = ptrStr(proj.Thrower.Name)
			throwerSteam = playerSteamID(proj.Thrower)
		}
		var gType string
		if proj.WeaponInstance != nil {
			gType = eqTypeLabel(proj.WeaponInstance.Type)
		}
		pid := proj.UniqueID()
		appendFlightSample(proj)
		grenadeEvents = append(grenadeEvents, GrenadeEvent{
			EventType:      "throw",
			Tick:           ptrInt(tick()),
			ThrowerName:    throwerName,
			ThrowerSteamId: throwerSteam,
			ThrowerUserId:  playerUserID(proj.Thrower),
			GrenadeType:    gType,
			X:              ptrFloat(pos.X),
			Y:              ptrFloat(pos.Y),
			Z:              ptrFloat(pos.Z),
			ProjectileId:   &pid,
		})
	})

	p.RegisterEventHandler(func(e events.GrenadeProjectileDestroy) {
		proj := e.Projectile
		if proj == nil {
			return
		}
		pos := proj.Position()
		var throwerName *string
		var throwerSteam *uint64
		if proj.Thrower != nil {
			throwerName = ptrStr(proj.Thrower.Name)
			throwerSteam = playerSteamID(proj.Thrower)
		}
		var gType string
		if proj.WeaponInstance != nil {
			gType = eqTypeLabel(proj.WeaponInstance.Type)
		}
		pid := proj.UniqueID()
		traj := mergeGrenadeTrajectory(proj)
		grenadeEvents = append(grenadeEvents, GrenadeEvent{
			EventType:      "destroy",
			Tick:           ptrInt(tick()),
			ThrowerName:    throwerName,
			ThrowerSteamId: throwerSteam,
			ThrowerUserId:  playerUserID(proj.Thrower),
			GrenadeType:    gType,
			X:              ptrFloat(pos.X),
			Y:              ptrFloat(pos.Y),
			Z:              ptrFloat(pos.Z),
			ProjectileId:   &pid,
			Trajectory:     traj,
		})
	})

	registerGrenadeDetonation := func(eventType string) func(events.GrenadeEvent) {
		return func(e events.GrenadeEvent) {
			t := tick()
			pos := e.Position
			grenadeEvents = append(grenadeEvents, GrenadeEvent{
				EventType:      eventType,
				Tick:           ptrInt(t),
				ThrowerName:    playerName(e.Thrower),
				ThrowerSteamId: playerSteamID(e.Thrower),
				ThrowerUserId:  playerUserID(e.Thrower),
				GrenadeType:    eqTypeLabel(e.GrenadeType),
				X:              ptrFloat(pos.X),
				Y:              ptrFloat(pos.Y),
				Z:              ptrFloat(pos.Z),
			})
		}
	}

	p.RegisterEventHandler(func(e events.FlashExplode) {
		registerGrenadeDetonation("flash_explode")(e.GrenadeEvent)
	})
	p.RegisterEventHandler(func(e events.HeExplode) {
		registerGrenadeDetonation("he_explode")(e.GrenadeEvent)
	})
	p.RegisterEventHandler(func(e events.SmokeStart) {
		registerGrenadeDetonation("smoke_start")(e.GrenadeEvent)
	})
	p.RegisterEventHandler(func(e events.SmokeExpired) {
		registerGrenadeDetonation("smoke_expired")(e.GrenadeEvent)
	})
	p.RegisterEventHandler(func(e events.DecoyStart) {
		registerGrenadeDetonation("decoy_start")(e.GrenadeEvent)
	})
	// InfernoStart covers molotov / incendiary fire start (Source 2-friendly).
	p.RegisterEventHandler(func(e events.InfernoStart) {
		if e.Inferno == nil {
			return
		}
		t := tick()
		pos := e.Inferno.Entity.Position()
		thrower := e.Inferno.Thrower()
		gType := "weapon_incgrenade"
		if thrower != nil {
			// Prefer molotov label when the thrower's team is T (common convention); keep networked type neutral.
			if thrower.Team == common.TeamTerrorists {
				gType = "weapon_molotov"
			}
		}
		grenadeEvents = append(grenadeEvents, GrenadeEvent{
			EventType:      "inferno_start",
			Tick:           ptrInt(t),
			ThrowerName:    playerName(thrower),
			ThrowerSteamId: playerSteamID(thrower),
			ThrowerUserId:  playerUserID(thrower),
			GrenadeType:    gType,
			X:              ptrFloat(pos.X),
			Y:              ptrFloat(pos.Y),
			Z:              ptrFloat(pos.Z),
		})
	})

	// ======================================================================
	// Parse
	// ======================================================================
	err = p.ParseToEnd()
	if err != nil {
		log.Printf("WARNING: parser returned error (partial data may be used): %v", err)
	}

	// ======================================================================
	// Post-processing
	// ======================================================================

	// -- Deduplicate & sort round starts --
	rsSet := map[int]struct{}{}
	for _, t := range roundStartTicks {
		rsSet[t] = struct{}{}
	}
	roundStartTicks = roundStartTicks[:0]
	for t := range rsSet {
		roundStartTicks = append(roundStartTicks, t)
	}
	sort.Ints(roundStartTicks)

	roundsPlayed := len(roundStartTicks)
	if roundsPlayed == 0 {
		deathCount := 0
		for _, c := range combatEvents {
			if c.EventType == "player_death" {
				deathCount++
			}
		}
		if deathCount > 0 {
			roundsPlayed = int(math.Max(1, math.Round(float64(deathCount)/7.0)))
		} else {
			roundsPlayed = 1
		}
	}

	// -- Build player list --
	gs := p.GameState()
	for _, player := range gs.Participants().All() {
		observePlayer(player)
	}
	players := make([]DemoPlayer, 0, len(playerOrder))
	for _, uid := range playerOrder {
		players = append(players, *playersByUID[uid])
	}

	// -- Reconcile combat weapon names --
	combatEvents = reconcileCombatWeapons(combatEvents)

	// -- Local player hints --
	localHints := buildLocalPlayerHints(players, weaponFires, combatEvents)

	// -- Behavioral profiles --
	profiles := buildBehavioralProfiles(players, roundStartTicks, roundsPlayed,
		weaponFires, combatEvents, utilityEvents, objectiveEvents)

	// -- Header info (gathered from ServerInfo net message + GameState) --
	var mapNamePtr *string
	if mapName != "" {
		mapNamePtr = ptrStr(mapName)
	}
	var serverN *string
	if capturedServerName != "" {
		serverN = ptrStr(capturedServerName)
	}

	tickRate := p.TickRate()
	if tickRate <= 0 {
		tickRate = 64
	}

	lastTick := gs.IngameTick()
	var tickCount *int
	var playbackSec *float64
	if lastTick > 0 {
		tickCount = ptrInt(lastTick)
		sec := float64(lastTick) / tickRate
		playbackSec = ptrFloat(sec)
	}

	var matchStartTickRaw *int
	matchStartSource := "demo_start_assumed"
	switch {
	case warmupEndTick != nil:
		matchStartTickRaw, matchStartSource = warmupEndTick, "warmup_end"
	case announceMatchStartTick != nil:
		matchStartTickRaw, matchStartSource = announceMatchStartTick, "announce_match_started"
	case matchStartEventTick != nil:
		matchStartTickRaw, matchStartSource = matchStartEventTick, "match_start_event"
	case hasMatchStartedTick != nil:
		matchStartTickRaw, matchStartSource = hasMatchStartedTick, "match_started_changed"
	case gameStartTickFromRules != nil:
		matchStartTickRaw = gameStartTickFromRules
		if *gameStartTickFromRules <= 0 {
			matchStartSource = "gamerules_game_start_before_demo"
		} else {
			matchStartSource = "gamerules_game_start"
		}
	default:
		matchStartTickRaw = ptrInt(0)
	}
	matchStartTick := ptrInt(max(0, *matchStartTickRaw))

	// Final cvar snapshot (ConVarsUpdated may miss values present only after full sync).
	captureGameModeCvars(gs.Rules().ConVars())
	// Prefer the roster accumulated during the demo over end-of-file Playing().
	// After the last round CS2 often moves everyone to Unassigned/Spectator, so
	// Playing() can be ≤4 and falsely label a 5v5 competitive match as wingman.
	playingCount := 0
	for _, dp := range playersByUID {
		if dp == nil || dp.IsBot {
			continue
		}
		if dp.Team == "Terrorist" || dp.Team == "CounterTerrorist" {
			playingCount++
		}
	}
	if playingCount == 0 {
		for _, pl := range gs.Participants().Playing() {
			if pl == nil {
				continue
			}
			if pl.Team == common.TeamTerrorists || pl.Team == common.TeamCounterTerrorists {
				playingCount++
			}
		}
	}
	modeLabel := labelGameMode(gameTypeVal, gameModeVal, playingCount)

	result := DemoParseResult{
		DemoPath:            *demoPath,
		ParsedAtUtc:         time.Now().UTC().Format(time.RFC3339),
		ParserEngine:        "demoinfocs-golang/v5",
		MapName:             mapNamePtr,
		ServerName:          serverN,
		TickCount:           tickCount,
		PlaybackTicks:       tickCount,
		PlaybackTimeSeconds: playbackSec,
		TickRate:            tickRate,
		GameType:            gameTypeVal,
		GameMode:            gameModeVal,
		GameModeLabel:       modeLabel,
		Players:             players,
		RoundStartTicks:     roundStartTicks,
		MatchStartTick:      matchStartTick,
		MatchStartTickRaw:   matchStartTickRaw,
		MatchStartSource:    matchStartSource,
		WeaponFireEvents:    weaponFires,
		PlayerStateSamples:  stateSamples,
		CombatEvents:        combatEvents,
		LocalPlayerHints:    localHints,
		UtilityEvents:       utilityEvents,
		ObjectiveEvents:     objectiveEvents,
		BehavioralProfiles:  profiles,
		GrenadeEvents:       grenadeEvents,
		EconomySnapshots:    economySnaps,
		RoundEndEvents:      roundEndEvents,
		WeaponSkinUsages:    buildWeaponSkinUsages(weaponFires, combatEvents),
	}

	// ======================================================================
	// Write JSON
	// ======================================================================
	if err := os.MkdirAll(*outDir, 0o755); err != nil {
		log.Fatalf("Cannot create output dir: %v", err)
	}
	baseName := strings.TrimSuffix(filepath.Base(*demoPath), filepath.Ext(*demoPath))
	stamp := time.Now().UTC().Format("20060102_150405")
	outPath := filepath.Join(*outDir, fmt.Sprintf("cs2_demo_parsed_%s_%s.json", baseName, stamp))

	data, err := json.MarshalIndent(result, "", "  ")
	if err != nil {
		log.Fatalf("JSON marshal error: %v", err)
	}
	if err := os.WriteFile(outPath, data, 0o644); err != nil {
		log.Fatalf("Cannot write output: %v", err)
	}

	fmt.Println(outPath)
}

// ---------------------------------------------------------------------------
// Post-processing helpers
// ---------------------------------------------------------------------------

func intOr(p *int, fallback int) int {
	if p == nil {
		return fallback
	}
	return *p
}

func parseIntLoose(s string) (int, error) {
	s = strings.TrimSpace(s)
	if s == "" {
		return 0, fmt.Errorf("empty")
	}
	var n int
	_, err := fmt.Sscanf(s, "%d", &n)
	return n, err
}

// labelGameMode maps Valve game_type/game_mode to a stable AimDNA label.
// Wingman = 0/2, Competitive = 0/1. Premier uses competitive rules on Valve MM
// (same 0/1); without extra MM signals we keep "competitive". Player-count
// fallback covers demos that never emitted the convars — playingCount should be
// the T/CT roster seen during the match, not a post-game Playing() snapshot.
func labelGameMode(gameType, gameMode *int, playingCount int) string {
	if gameType != nil && gameMode != nil {
		switch {
		case *gameType == 0 && *gameMode == 2:
			return "wingman"
		case *gameType == 0 && *gameMode == 1:
			return "competitive"
		case *gameType == 0 && *gameMode == 0:
			return "casual"
		case *gameType == 0 && *gameMode == 3:
			return "weapons_expert"
		case *gameType == 0 && *gameMode == 5:
			return "retakes"
		case *gameType == 1 && *gameMode == 0:
			return "arms_race"
		case *gameType == 1 && *gameMode == 2:
			return "deathmatch"
		default:
			return "other"
		}
	}
	if playingCount > 0 && playingCount <= 4 {
		return "wingman"
	}
	if playingCount >= 8 {
		return "competitive"
	}
	return "other"
}

func buildWeaponSkinUsages(fires []WeaponFireEvent, combats []CombatEvent) []WeaponSkinUsage {
	type key struct {
		uid    int
		weapon string
		paint  int
	}
	type agg struct {
		steam      *uint64
		name       *string
		kills      int
		fires      int
		wear       *float64
		statTrak   *int
		customName *string
	}
	m := map[key]*agg{}
	get := func(uid int, steam *uint64, name *string, weapon string, paint int) *agg {
		k := key{uid, weapon, paint}
		a, ok := m[k]
		if !ok {
			a = &agg{steam: steam, name: name}
			m[k] = a
		}
		if a.steam == nil && steam != nil {
			a.steam = steam
		}
		if a.name == nil && name != nil {
			a.name = name
		}
		return a
	}

	for _, f := range fires {
		if f.UserId == nil || f.Weapon == nil || f.PaintKit == nil || *f.PaintKit <= 0 {
			continue
		}
		a := get(*f.UserId, f.SteamId, f.PlayerName, *f.Weapon, *f.PaintKit)
		a.fires++
		if a.wear == nil && f.PaintWear != nil {
			a.wear = f.PaintWear
		}
		if a.statTrak == nil && f.StatTrak != nil {
			a.statTrak = f.StatTrak
		}
		if a.customName == nil && f.CustomName != nil {
			a.customName = f.CustomName
		}
	}
	for _, e := range combats {
		if e.EventType != "player_death" || e.AttackerUserId == nil || e.Weapon == nil || e.PaintKit == nil || *e.PaintKit <= 0 {
			continue
		}
		a := get(*e.AttackerUserId, e.AttackerSteamId, e.AttackerName, *e.Weapon, *e.PaintKit)
		a.kills++
		if a.wear == nil && e.PaintWear != nil {
			a.wear = e.PaintWear
		}
		if a.statTrak == nil && e.StatTrak != nil {
			a.statTrak = e.StatTrak
		}
		if a.customName == nil && e.CustomName != nil {
			a.customName = e.CustomName
		}
	}

	out := make([]WeaponSkinUsage, 0, len(m))
	for k, a := range m {
		uid := k.uid
		out = append(out, WeaponSkinUsage{
			SteamId:    a.steam,
			UserId:     &uid,
			PlayerName: a.name,
			Weapon:     k.weapon,
			PaintKit:   k.paint,
			Kills:      a.kills,
			Fires:      a.fires,
			PaintWear:  a.wear,
			StatTrak:   a.statTrak,
			CustomName: a.customName,
		})
	}
	sort.Slice(out, func(i, j int) bool {
		if out[i].Kills != out[j].Kills {
			return out[i].Kills > out[j].Kills
		}
		if out[i].Fires != out[j].Fires {
			return out[i].Fires > out[j].Fires
		}
		return out[i].Weapon < out[j].Weapon
	})
	return out
}

func reconcileCombatWeapons(events []CombatEvent) []CombatEvent {
	if len(events) == 0 {
		return events
	}
	type key struct {
		Tick     int
		Attacker int
		Victim   int
	}
	deathWeapons := map[key]string{}
	for _, e := range events {
		if e.EventType != "player_death" || e.Tick == nil {
			continue
		}
		if e.Weapon != nil && strings.HasPrefix(*e.Weapon, "weapon_") {
			deathWeapons[key{*e.Tick, intOr(e.AttackerUserId, -1), intOr(e.VictimUserId, -1)}] = *e.Weapon
		}
	}
	result := make([]CombatEvent, 0, len(events))
	for _, e := range events {
		if e.EventType == "player_hurt" && e.Tick != nil {
			k := key{*e.Tick, intOr(e.AttackerUserId, -1), intOr(e.VictimUserId, -1)}
			if dw, ok := deathWeapons[k]; ok {
				if e.Weapon == nil || !strings.HasPrefix(*e.Weapon, "weapon_") {
					e.Weapon = ptrStr(dw)
				}
			}
		}
		result = append(result, e)
	}
	return result
}

func buildLocalPlayerHints(players []DemoPlayer, fires []WeaponFireEvent, combats []CombatEvent) []LocalPlayerHint {
	type counts struct {
		fires, hurts, deaths int
	}
	m := map[int]*counts{}
	get := func(uid int) *counts {
		c, ok := m[uid]
		if !ok {
			c = &counts{}
			m[uid] = c
		}
		return c
	}
	for _, f := range fires {
		if f.UserId != nil {
			get(*f.UserId).fires++
		}
	}
	for _, e := range combats {
		if e.AttackerUserId != nil && e.EventType == "player_hurt" {
			get(*e.AttackerUserId).hurts++
		}
		if e.VictimUserId != nil && e.EventType == "player_death" {
			get(*e.VictimUserId).deaths++
		}
	}
	byUID := map[int]DemoPlayer{}
	for _, pl := range players {
		if pl.UserId != nil {
			byUID[*pl.UserId] = pl
		}
	}
	var hints []LocalPlayerHint
	for uid, c := range m {
		h := LocalPlayerHint{
			UserId:          uid,
			WeaponFireCount: c.fires,
			HurtGivenCount:  c.hurts,
			DeathCount:      c.deaths,
		}
		if pl, ok := byUID[uid]; ok {
			h.PlayerName = pl.Name
			if pl.SteamId != nil {
				h.SteamId = *pl.SteamId
			}
		}
		hints = append(hints, h)
	}
	sort.Slice(hints, func(i, j int) bool {
		if hints[i].WeaponFireCount != hints[j].WeaponFireCount {
			return hints[i].WeaponFireCount > hints[j].WeaponFireCount
		}
		if hints[i].HurtGivenCount != hints[j].HurtGivenCount {
			return hints[i].HurtGivenCount > hints[j].HurtGivenCount
		}
		return hints[i].UserId < hints[j].UserId
	})
	return hints
}

func buildBehavioralProfiles(
	players []DemoPlayer,
	roundStartTicks []int,
	roundsPlayed int,
	fires []WeaponFireEvent,
	combats []CombatEvent,
	utilities []UtilityEvent,
	objectives []ObjectiveEvent,
) []BehavioralProfile {
	roundsCount := roundsPlayed
	if roundsCount < 1 {
		roundsCount = 1
	}
	type entry struct {
		steamID uint64
		stats   *behavioralStats
	}
	byUID := map[int]*entry{}
	for _, pl := range players {
		if pl.UserId == nil {
			continue
		}
		var sid uint64
		if pl.SteamId != nil {
			sid = *pl.SteamId
		}
		byUID[*pl.UserId] = &entry{steamID: sid, stats: &behavioralStats{PlayerName: pl.Name, Team: pl.Team}}
	}
	getOrCreate := func(uid *int, sid *uint64, name *string) *behavioralStats {
		if uid == nil {
			return nil
		}
		if e, ok := byUID[*uid]; ok {
			if e.stats.PlayerName == "" && name != nil {
				e.stats.PlayerName = *name
			}
			if e.steamID == 0 && sid != nil {
				e.steamID = *sid
			}
			return e.stats
		}
		n := fmt.Sprintf("user_%d", *uid)
		if name != nil && *name != "" {
			n = *name
		}
		e := &entry{stats: &behavioralStats{PlayerName: n}}
		if sid != nil {
			e.steamID = *sid
		}
		byUID[*uid] = e
		return e.stats
	}

	for _, f := range fires {
		s := getOrCreate(f.UserId, f.SteamId, f.PlayerName)
		if s == nil {
			continue
		}
		s.ShotsFired++
		if f.Tick != nil && isEarlyRoundFire(*f.Tick, roundStartTicks) {
			s.EarlyRoundShots++
		}
	}

	for _, e := range combats {
		if e.EventType == "player_hurt" {
			if s := getOrCreate(e.AttackerUserId, e.AttackerSteamId, e.AttackerName); s != nil {
				s.HitsGiven++
				if e.Damage != nil {
					s.DamageGiven += max(0, *e.Damage)
				}
			}
		}
		if e.EventType == "player_death" {
			if s := getOrCreate(e.AttackerUserId, e.AttackerSteamId, e.AttackerName); s != nil {
				s.Kills++
				if e.HitGroup != nil && *e.HitGroup == 1 {
					s.HeadshotKills++
				}
			}
			if s := getOrCreate(e.VictimUserId, e.VictimSteamId, e.VictimName); s != nil {
				s.Deaths++
			}
		}
	}

	for _, e := range utilities {
		s := getOrCreate(e.ThrowerUserId, e.ThrowerSteamId, e.ThrowerName)
		if s == nil {
			continue
		}
		switch e.EventType {
		case "flash_effect":
			s.FlashCount++
			if e.EffectDurationSeconds != nil {
				s.FlashDurationGivenSeconds += math.Max(0, *e.EffectDurationSeconds)
			}
		case "he_damage":
			if e.Damage != nil {
				s.HeGrenadeDamage += max(0, *e.Damage)
			}
		}
	}

	for _, e := range objectives {
		s := getOrCreate(e.PlayerUserId, e.PlayerSteamId, e.PlayerName)
		if s == nil {
			continue
		}
		switch e.EventType {
		case "bomb_planted":
			s.BombPlants++
		case "bomb_defused":
			s.BombDefuses++
		}
	}

	var profiles []BehavioralProfile
	for uid, e := range byUID {
		s := e.stats
		hsPercent := 0.0
		if s.Kills > 0 {
			hsPercent = 100.0 * float64(s.HeadshotKills) / float64(s.Kills)
		}
		adr := float64(s.DamageGiven) / float64(roundsCount)
		accuracy := 0.0
		if s.ShotsFired > 0 {
			accuracy = 100.0 * float64(s.HitsGiven) / float64(s.ShotsFired)
		}
		entryIdx := 0.0
		if s.ShotsFired > 0 {
			entryIdx = 100.0 * float64(s.EarlyRoundShots) / float64(s.ShotsFired)
		}
		profiles = append(profiles, BehavioralProfile{
			SteamId:                   e.steamID,
			UserId:                    uid,
			PlayerName:                s.PlayerName,
			Team:                      s.Team,
			Kills:                     s.Kills,
			Deaths:                    s.Deaths,
			HeadshotKills:             s.HeadshotKills,
			HeadshotPercent:           hsPercent,
			DamageGiven:               s.DamageGiven,
			Adr:                       adr,
			ShotsFired:                s.ShotsFired,
			HitsGiven:                 s.HitsGiven,
			EstimatedAccuracyPercent:  accuracy,
			EarlyRoundShots:           s.EarlyRoundShots,
			EntryIndexPercent:         entryIdx,
			FlashCount:                s.FlashCount,
			FlashDurationGivenSeconds: s.FlashDurationGivenSeconds,
			HeGrenadeDamage:           s.HeGrenadeDamage,
			BombPlants:                s.BombPlants,
			BombDefuses:               s.BombDefuses,
		})
	}
	sort.Slice(profiles, func(i, j int) bool {
		if profiles[i].Adr != profiles[j].Adr {
			return profiles[i].Adr > profiles[j].Adr
		}
		if profiles[i].Kills != profiles[j].Kills {
			return profiles[i].Kills > profiles[j].Kills
		}
		return profiles[i].UserId < profiles[j].UserId
	})
	return profiles
}

func max(a, b int) int {
	if a > b {
		return a
	}
	return b
}

// safeInt reads an optional controller property; older demos or bots may not carry it.
func safeInt(get func() int) (v int) {
	defer func() {
		if recover() != nil {
			v = 0
		}
	}()
	return get()
}
