using System;
using System.Collections.Generic;
using UnityEngine;

namespace PokeMaster.Battle
{
    /// <summary>
    /// Complete 18-type Pokedaichien elemental effectiveness chart.
    /// Matches element tokens found in pokedex_database.json (e.g. EFire, EWater, EGrass, EOverground, ESuperPower, ESprite, EInsect, EEvil).
    /// </summary>
    public static class ElementEffectiveness
    {
        private static readonly Dictionary<string, Dictionary<string, float>> Chart =
            new Dictionary<string, Dictionary<string, float>>(StringComparer.OrdinalIgnoreCase)
            {
                ["ENormal"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["ERock"] = 0.5f, ["ESteel"] = 0.5f, ["EGhost"] = 0f },
                ["EFire"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["EGrass"] = 2f, ["EIce"] = 2f, ["EInsect"] = 2f, ["ESteel"] = 2f, ["EFire"] = 0.5f, ["EWater"] = 0.5f, ["ERock"] = 0.5f, ["EDragon"] = 0.5f },
                ["EWater"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["EFire"] = 2f, ["EOverground"] = 2f, ["ERock"] = 2f, ["EWater"] = 0.5f, ["EGrass"] = 0.5f, ["EDragon"] = 0.5f },
                ["EElectric"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["EWater"] = 2f, ["EFly"] = 2f, ["EElectric"] = 0.5f, ["EGrass"] = 0.5f, ["EDragon"] = 0.5f, ["EOverground"] = 0f },
                ["EGrass"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["EWater"] = 2f, ["EOverground"] = 2f, ["ERock"] = 2f, ["EFire"] = 0.5f, ["EGrass"] = 0.5f, ["EPoison"] = 0.5f, ["EFly"] = 0.5f, ["EInsect"] = 0.5f, ["EDragon"] = 0.5f, ["ESteel"] = 0.5f },
                ["EIce"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["EGrass"] = 2f, ["EOverground"] = 2f, ["EFly"] = 2f, ["EDragon"] = 2f, ["EFire"] = 0.5f, ["EWater"] = 0.5f, ["EIce"] = 0.5f, ["ESteel"] = 0.5f },
                ["EFight"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["ENormal"] = 2f, ["EIce"] = 2f, ["ERock"] = 2f, ["EEvil"] = 2f, ["ESteel"] = 2f, ["EPoison"] = 0.5f, ["EFly"] = 0.5f, ["ESuperPower"] = 0.5f, ["EInsect"] = 0.5f, ["ESprite"] = 0.5f, ["EGhost"] = 0f },
                ["EPoison"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["EGrass"] = 2f, ["ESprite"] = 2f, ["EPoison"] = 0.5f, ["EOverground"] = 0.5f, ["ERock"] = 0.5f, ["EGhost"] = 0.5f, ["ESteel"] = 0f },
                ["EOverground"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["EFire"] = 2f, ["EElectric"] = 2f, ["EPoison"] = 2f, ["ERock"] = 2f, ["ESteel"] = 2f, ["EGrass"] = 0.5f, ["EInsect"] = 0.5f, ["EFly"] = 0f },
                ["EFly"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["EGrass"] = 2f, ["EFight"] = 2f, ["EInsect"] = 2f, ["EElectric"] = 0.5f, ["ERock"] = 0.5f, ["ESteel"] = 0.5f },
                ["ESuperPower"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["EFight"] = 2f, ["EPoison"] = 2f, ["ESuperPower"] = 0.5f, ["ESteel"] = 0.5f, ["EEvil"] = 0f },
                ["EInsect"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["EGrass"] = 2f, ["ESuperPower"] = 2f, ["EEvil"] = 2f, ["EFire"] = 0.5f, ["EFight"] = 0.5f, ["EPoison"] = 0.5f, ["EFly"] = 0.5f, ["EGhost"] = 0.5f, ["ESteel"] = 0.5f, ["ESprite"] = 0.5f },
                ["ERock"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["EFire"] = 2f, ["EIce"] = 2f, ["EFly"] = 2f, ["EInsect"] = 2f, ["EFight"] = 0.5f, ["EOverground"] = 0.5f, ["ESteel"] = 0.5f },
                ["EGhost"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["ESuperPower"] = 2f, ["EGhost"] = 2f, ["EEvil"] = 0.5f, ["ENormal"] = 0f },
                ["EDragon"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["EDragon"] = 2f, ["ESteel"] = 0.5f, ["ESprite"] = 0f },
                ["EEvil"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["ESuperPower"] = 2f, ["EGhost"] = 2f, ["EFight"] = 0.5f, ["EEvil"] = 0.5f, ["ESprite"] = 0.5f },
                ["ESteel"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["EIce"] = 2f, ["ERock"] = 2f, ["ESprite"] = 2f, ["EFire"] = 0.5f, ["EWater"] = 0.5f, ["EElectric"] = 0.5f, ["ESteel"] = 0.5f },
                ["ESprite"] = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { ["EFight"] = 2f, ["EDragon"] = 2f, ["EEvil"] = 2f, ["EFire"] = 0.5f, ["EPoison"] = 0.5f, ["ESteel"] = 0.5f },
            };

        public static string Normalize(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "ENormal";
            string s = raw.Trim().ToLowerInvariant();
            switch (s)
            {
                case "fire":
                case "efire": return "EFire";
                case "water":
                case "ewater": return "EWater";
                case "grass":
                case "egrass": return "EGrass";
                case "electric":
                case "eelectric": return "EElectric";
                case "ice":
                case "eice": return "EIce";
                case "fight":
                case "efight":
                case "fighting":
                case "efighting": return "EFight";
                case "poison":
                case "epoison": return "EPoison";
                case "ground":
                case "eground":
                case "overground":
                case "eoverground": return "EOverground";
                case "fly":
                case "efly":
                case "flying":
                case "eflying": return "EFly";
                case "psychic":
                case "epsychic":
                case "superpower":
                case "esuperpower": return "ESuperPower";
                case "bug":
                case "ebug":
                case "insect":
                case "einsect": return "EInsect";
                case "rock":
                case "erock": return "ERock";
                case "ghost":
                case "eghost": return "EGhost";
                case "dragon":
                case "edragon": return "EDragon";
                case "dark":
                case "edark":
                case "evil":
                case "eevil": return "EEvil";
                case "steel":
                case "esteel": return "ESteel";
                case "fairy":
                case "efairy":
                case "sprite":
                case "esprite": return "ESprite";
                case "fullproperty":
                case "efullproperty": return "EFullProperty";
                case "none":
                case "enone":
                case "noneproperty":
                case "enoneproperty": return "ENone";
                default: return "ENormal";
            }
        }

        public static float GetMultiplier(string attackElement, string[] defenderElements)
        {
            string atk = Normalize(attackElement);
            if (atk == "EFullProperty") return 2f;
            if (atk == "ENone") return 1f;
            if (!Chart.TryGetValue(atk, out var row) || defenderElements == null || defenderElements.Length == 0)
                return 1f;

            float mult = 1f;
            for (int i = 0; i < defenderElements.Length; i++)
            {
                string def = Normalize(defenderElements[i]);
                if (def == "ENone" || def == "EFullProperty") continue;
                if (row.TryGetValue(def, out float factor))
                    mult *= factor;
            }
            return mult;
        }

        public static string GetDisplayName(string raw)
        {
            switch (Normalize(raw))
            {
                case "EFire": return "Fire";
                case "EWater": return "Water";
                case "EGrass": return "Grass";
                case "EElectric": return "Electric";
                case "EIce": return "Ice";
                case "EFight": return "Fight";
                case "EPoison": return "Poison";
                case "EOverground": return "Ground";
                case "EFly": return "Flying";
                case "ESuperPower": return "Psychic";
                case "EInsect": return "Bug";
                case "ERock": return "Rock";
                case "EGhost": return "Ghost";
                case "EDragon": return "Dragon";
                case "EEvil": return "Dark";
                case "ESteel": return "Steel";
                case "ESprite": return "Fairy";
                case "EFullProperty": return "Almighty";
                case "ENone": return "Neutral";
                default: return "Normal";
            }
        }

        public static string GetBadgeText(float mult)
        {
            if (mult <= 0.01f) return "IMMUNE";
            if (mult >= 1.99f) return "SUPER EFFECTIVE!";
            if (mult <= 0.51f) return "Not very effective";
            return "";
        }

        public static Color GetColor(string raw)
        {
            switch (Normalize(raw))
            {
                case "EFire": return new Color(0.95f, 0.42f, 0.22f);
                case "EWater": return new Color(0.24f, 0.62f, 0.96f);
                case "EGrass": return new Color(0.32f, 0.78f, 0.36f);
                case "EElectric": return new Color(0.96f, 0.80f, 0.16f);
                case "EIce": return new Color(0.45f, 0.86f, 0.94f);
                case "EFight": return new Color(0.78f, 0.28f, 0.22f);
                case "EPoison": return new Color(0.68f, 0.30f, 0.76f);
                case "EOverground": return new Color(0.82f, 0.68f, 0.34f);
                case "EFly": return new Color(0.58f, 0.70f, 0.96f);
                case "ESuperPower": return new Color(0.94f, 0.38f, 0.62f);
                case "EInsect": return new Color(0.64f, 0.74f, 0.18f);
                case "ERock": return new Color(0.70f, 0.60f, 0.38f);
                case "EGhost": return new Color(0.46f, 0.38f, 0.68f);
                case "EDragon": return new Color(0.44f, 0.30f, 0.92f);
                case "EEvil": return new Color(0.36f, 0.30f, 0.30f);
                case "ESteel": return new Color(0.62f, 0.68f, 0.74f);
                case "ESprite": return new Color(0.96f, 0.60f, 0.82f);
                default: return new Color(0.62f, 0.64f, 0.66f);
            }
        }
    }
}
