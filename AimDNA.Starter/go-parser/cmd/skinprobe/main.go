package main

import (
	"fmt"
	"math"
	"os"
	"strings"

	demoinfocs "github.com/markus-wa/demoinfocs-golang/v5/pkg/demoinfocs"
	events "github.com/markus-wa/demoinfocs-golang/v5/pkg/demoinfocs/events"
	st "github.com/markus-wa/demoinfocs-golang/v5/pkg/demoinfocs/sendtables"
)

func main() {
	if len(os.Args) < 2 {
		fmt.Fprintln(os.Stderr, "usage: skinprobe <demo.dem>")
		os.Exit(2)
	}
	f, err := os.Open(os.Args[1])
	if err != nil {
		panic(err)
	}
	defer f.Close()
	p := demoinfocs.NewParser(f)
	defer p.Close()

	dumped := 0
	p.RegisterEventHandler(func(e events.Kill) {
		if dumped >= 6 || e.Weapon == nil || e.Weapon.Entity == nil {
			return
		}
		ent := e.Weapon.Entity
		fmt.Printf("\n=== kill weapon entity id=%d type=%s ===\n", ent.ID(), e.Weapon.Type.String())
		for _, name := range []string{
			"m_nFallbackPaintKit", "m_nFallbackSeed", "m_flFallbackWear", "m_nFallbackStatTrak",
			"m_iItemDefinitionIndex", "m_AttributeManager.m_Item.m_iItemDefinitionIndex",
			"m_AttributeManager.m_Item.m_iEntityQuality", "m_AttributeManager.m_Item.m_iItemIDHigh",
			"m_AttributeManager.m_Item.m_iItemIDLow", "m_AttributeManager.m_Item.m_szCustomName",
		} {
			dumpProp(ent, name)
		}
		const pref = "m_AttributeManager.m_Item.m_NetworkedDynamicAttributesForDemos.m_Attributes."
		for i := 0; i < 12; i++ {
			dumpProp(ent, fmt.Sprintf("%s%03d.m_iAttributeDefinitionIndex", pref, i))
			dumpProp(ent, fmt.Sprintf("%s%03d.m_iRawValue32", pref, i))
		}
		interesting := 0
		for _, prop := range ent.Properties() {
			n := prop.Name()
			if strings.Contains(n, "Paint") || strings.Contains(n, "Fallback") ||
				strings.Contains(n, "Attribute") || strings.Contains(n, "m_Item") {
				if interesting < 50 {
					fmt.Printf("  PROP %-80s %s\n", n, summarize(prop.Value()))
					interesting++
				}
			}
		}
		fmt.Printf("  interesting props listed: %d (total props %d)\n", interesting, len(ent.Properties()))
		dumped++
	})

	_ = p.ParseToEnd()
}

func dumpProp(ent st.Entity, name string) {
	v, ok := ent.PropertyValue(name)
	if !ok || v.Any == nil {
		fmt.Printf("  %-90s MISSING\n", name)
		return
	}
	fmt.Printf("  %-90s %s\n", name, summarize(v))
}

func summarize(v st.PropertyValue) string {
	switch x := v.Any.(type) {
	case float32:
		return fmt.Sprintf("float32=%v", x)
	case float64:
		return fmt.Sprintf("float64=%v", x)
	case int:
		return fmt.Sprintf("int=%d bitsf=%v", x, math.Float32frombits(uint32(x)))
	case int32:
		return fmt.Sprintf("int32=%d bitsf=%v", x, math.Float32frombits(uint32(x)))
	case uint32:
		return fmt.Sprintf("uint32=%d bitsf=%v", x, math.Float32frombits(x))
	case int64:
		return fmt.Sprintf("int64=%d", x)
	case uint64:
		return fmt.Sprintf("uint64=%d", x)
	case string:
		return fmt.Sprintf("str=%q", x)
	case bool:
		return fmt.Sprintf("bool=%v", x)
	default:
		return fmt.Sprintf("Any=%T %#v", v.Any, v.Any)
	}
}
