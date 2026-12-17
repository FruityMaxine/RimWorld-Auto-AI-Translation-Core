// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 RCLE contributors
// Part of RCLE (RimWorld Context-aware AI Localization Engine), added 2026-12-17.

using System;
using System.Collections.Generic;

namespace Rcle.Core.Context
{
    /// <summary>题材规则：命中任一关键词即把 Genre 加入（允许同一 Mod 多个题材）。</summary>
    public sealed class ProfileGenreRule
    {
        public string Genre { get; set; }
        public string[] Keywords { get; set; }
        /// <summary>并列时的排序优先级，数字越小越靠前。</summary>
        public int Priority { get; set; }
    }

    /// <summary>字段推断规则：按命中的不同关键词数量选出该字段的唯一取值；并列时 Priority 小者优先。</summary>
    public sealed class ProfileFieldRule
    {
        /// <summary>取值为 <see cref="ProfileRuleFields"/> 中的常量。</summary>
        public string Field { get; set; }
        public string Value { get; set; }
        public string[] Keywords { get; set; }
        public int Priority { get; set; }
    }

    /// <summary>概念规则：命中任一关键词即把 Concept 加入 MajorConcepts。</summary>
    public sealed class ProfileConceptRule
    {
        public string Concept { get; set; }
        public string[] Keywords { get; set; }
    }

    /// <summary>Profile 的可推断字段标识。</summary>
    public static class ProfileRuleFields
    {
        public const string Technology = "technology";
        public const string Era = "era";
        public const string World = "world";
        public const string Social = "social";
        public const string Military = "military";
        public const string Religion = "religion";
    }

    /// <summary>写入 SourceMetadata 的规则词表来源名。</summary>
    public static class ProfileRuleSources
    {
        public const string Genre = "rules.genre_lexicon";
        public const string Technology = "rules.technology_lexicon";
        public const string Era = "rules.era_lexicon";
        public const string World = "rules.world_lexicon";
        public const string Social = "rules.social_lexicon";
        public const string Military = "rules.military_lexicon";
        public const string Religion = "rules.religion_lexicon";
        public const string Concept = "rules.concept_lexicon";
        public const string Suggestion = "ai_suggestion";
    }

    /// <summary>
    /// 透明的规则词表（rules.v1）。所有推断仅来自这里的显式关键词命中，便于审计与测试：
    /// 英文关键词使用“词边界 + 大小写不敏感”匹配（"lord" 不会命中 "landlord"），
    /// 中文关键词按子串匹配。字段取值用中文描述，Genre 使用英文小写 slug。
    /// 没有命中时对应字段保持空字符串/空数组，由调用方决定是否使用 ProfileSuggestion 补空。
    /// </summary>
    public static class ProfileRuleLexicon
    {
        public const string LexiconVersion = "rules.v1";

        /// <summary>题材词表。定义顺序即并列时的优先级（sci-fi 10 … post-apocalyptic 70）。</summary>
        public static readonly IReadOnlyList<ProfileGenreRule> GenreRules = new ProfileGenreRule[]
        {
            Genre("sci-fi", 10,
                "sci-fi", "scifi", "sci fi", "science fiction", "science-fiction",
                "starship", "starships", "spaceship", "spaceships", "spacecraft", "voidship",
                "interstellar", "galactic", "galaxy", "star system", "star systems", "orbital",
                "orbital station", "space station", "space colony", "space colonies",
                "cyberpunk", "cybernetics", "cybernetic", "cyborg", "cyborgs", "android", "androids",
                "robot", "robots", "robotics", "neural", "neural interface", "neural implant",
                "quantum", "nanite", "nanites", "nanotechnology", "nanobot", "nanobots",
                "futuristic", "high-tech", "high tech", "hightech", "ultratech", "ultra-tech",
                "glitterworld", "glitterworlds", "spacer", "spacers",
                "warp drive", "warp travel", "ftl", "hyperspace", "antimatter",
                "plasma weapon", "plasma weapons", "laser weapon", "laser weapons",
                "energy weapon", "energy weapons", "mech", "mechs", "mech suit", "mech suits",
                "artificial intelligence", "machine intelligence", "sentient ai",
                "hologram", "holograms", "terraform", "terraforming", "exoplanet", "exoplanets",
                "alien", "aliens", "科幻", "星际", "星舰", "宇宙飞船", "太空船", "赛博", "赛博朋克",
                "神经接口", "量子", "纳米", "仿生人", "机器人", "人工智能", "外星",
                "高科技", "未来科技", "曲速", "超光速"),
            Genre("medieval", 20,
                "medieval", "medieval era", "mediaeval", "middle ages", "middle-age",
                "knight", "knights", "knightly", "chivalry", "chivalric",
                "lord", "lords", "liege", "liege lord", "vassal", "vassals", "fief", "fiefs",
                "feudal", "feudalism", "manor", "manors", "serf", "serfs", "peasant", "peasants",
                "nobility", "noble", "nobles", "kingdom", "kingdoms", "monarch", "monarchy",
                "throne", "baron", "barony", "duke", "duchy", "earl",
                "castle", "castles", "crusade", "crusades", "crusader", "crusaders",
                "templar", "templars", "inquisition", "heraldry", "heraldic",
                "longbow", "crossbow", "crossbows", "pikeman", "pikemen", "man-at-arms",
                "men-at-arms", "trebuchet", "catapult", "siege", "blacksmith", "smithy",
                "tavern", "taverns", "black plague", "bubonic plague", "medieval world",
                "中世纪", "骑士", "领主", "庄园", "封地", "封建", "封臣", "农奴", "王国",
                "王座", "十字军", "骑士团", "城堡", "冷兵器", "长弓", "弩"),
            Genre("fantasy", 30,
                "fantasy", "high fantasy", "dark fantasy", "low fantasy", "magic", "magical",
                "mage", "mages", "wizard", "wizards", "witch", "witches", "sorcerer", "sorcerers",
                "sorcery", "warlock", "warlocks", "spell", "spells", "spellbook", "spellcasting",
                "enchantment", "enchantments", "enchanted", "enchant", "rune", "runes", "runic",
                "arcane", "mana", "potion", "potions", "alchemy", "alchemist", "alchemists",
                "dragon", "dragons", "elf", "elves", "elven", "dwarf", "dwarves", "dwarven",
                "goblin", "goblins", "orc", "orcs", "orcish", "fairy", "fairies", "fae",
                "mythical", "mythology", "dungeon", "dungeons", "paladin", "paladins",
                "cleric", "clerics", "necromancer", "necromancy", "undead", "vampire", "vampires",
                "werewolf", "werewolves", "summoner", "conjure", "conjuration",
                "奇幻", "魔法", "法术", "巫师", "法师", "巫术", "咒语", "符文", "巨龙", "龙族",
                "精灵", "矮人", "哥布林", "兽人", "地下城", "炼金", "药水"),
            Genre("horror", 40,
                "horror", "cosmic horror", "lovecraft", "lovecraftian", "eldritch", "cthulhu",
                "occult", "occultism", "cult", "cults", "cultist", "cultists",
                "zombie", "zombies", "undead", "ghost", "ghosts", "haunted", "haunting",
                "paranormal", "supernatural", "nightmare", "nightmares", "sanity", "insanity",
                "madness", "dark fantasy", "grimdark", "gore", "gory", "body horror",
                "demon", "demons", "demonic", "devil", "devils", "hellish",
                "vampire", "vampires", "werewolf", "werewolves", "plague", "plagues", "pestilence",
                "mutation", "mutations", "mutated", "mutant", "mutants", "abomination", "abominations",
                "fleshy", "necromancy", "necromancer", "summoning", "gibs", "butcher", "cannibal", "cannibals",
                "恐怖", "克苏鲁", "邪教", "诡异", "惊悚", "僵尸", "丧尸", "亡灵", "幽灵", "闹鬼",
                "噩梦", "疯狂", "理智", "恶魔", "地狱", "变异", "血肉", "食人"),
            Genre("industrial", 50,
                "industrial", "industrialization", "industrialisation", "industrial revolution",
                "industrial age", "steampunk", "steam-powered", "steam powered", "steam power",
                "steam engine", "steam engines", "factory", "factories", "foundry", "foundries",
                "locomotive", "locomotives", "railway", "railways", "railroad", "railroads",
                "mechanized", "mechanised", "assembly line", "mass production", "victorian",
                "victorian era", "coal-powered", "coal power", "smelter", "smelters",
                "textile mill", "mill town", "gearworks", "clockwork", "heavy industry",
                "manufacturing", "manufacturing plant",
                "工业", "工业化", "蒸汽朋克", "蒸汽机", "工厂", "车间", "铁路", "机械化",
                "机械时代", "维多利亚", "内燃机", "装配线"),
            Genre("modern", 60,
                "modern", "modern-day", "modern day", "contemporary", "present-day", "present day",
                "21st century", "20th century", "twentieth century", "twenty-first century",
                "world war", "world war i", "world war ii", "ww1", "ww2", "wwi", "wwii", "cold war",
                "modern warfare", "modern military", "modern weapons",
                "assault rifle", "assault rifles", "sniper rifle", "sniper rifles",
                "firearm", "firearms", "handgun", "handguns", "pistol", "pistols",
                "special forces", "swat", "police", "metropolis", "megacity",
                "hacker", "hackers", "hacking", "internet", "smartphone", "smartphones",
                "computer", "computers", "automobile", "automobiles", "helicopter", "helicopters",
                "battle tank", "battle tanks", "armored vehicle", "armored vehicles",
                "armoured vehicle", "armoured vehicles", "modern conflict",
                "现代", "当代", "近现代", "一战", "二战", "世界大战", "冷战", "现代战争",
                "枪械", "步枪", "狙击枪", "特种部队", "特警", "警察", "黑客", "互联网",
                "智能手机", "电脑", "汽车", "直升机", "坦克", "装甲车"),
            Genre("post-apocalyptic", 70,
                "post-apocalyptic", "post apocalyptic", "postapocalyptic", "post-apocalypse",
                "post apocalypse", "wasteland", "wastelands", "fallout", "nuclear apocalypse",
                "nuclear winter", "after the apocalypse", "apocalypse", "apocalyptic",
                "end of the world", "survivalist", "survivalists", "ruined city", "ruined cities",
                "scavenger", "scavengers", "废土", "末世", "末日", "后启示录", "核战", "核冬天", "拾荒")
        };

        /// <summary>字段推断词表（科技水平 / 历史时代 / 世界观 / 社会结构 / 军事体系 / 宗教体系）。</summary>
        public static readonly IReadOnlyList<ProfileFieldRule> FieldRules = new ProfileFieldRule[]
        {
            // ---------------- TechnologyLevel ----------------
            Field(ProfileRuleFields.Technology, "高科技（未来／星际）", 10,
                "high-tech", "high tech", "hightech", "high technology", "ultratech", "ultra-tech",
                "ultra tech", "advanced technology", "glitterworld", "glitterworlds", "spacer", "spacers",
                "futuristic", "sci-fi", "scifi", "science fiction", "starship", "starships",
                "spaceship", "spaceships", "spacecraft", "interstellar", "galactic", "orbital",
                "cybernetic", "cybernetics", "cyborg", "cyborgs", "neural", "quantum",
                "nanite", "nanites", "nanotechnology", "android", "androids", "robot", "robots",
                "robotics", "artificial intelligence", "machine intelligence", "ftl", "warp drive",
                "warp travel", "hyperspace", "antimatter", "fusion reactor", "fusion power",
                "plasma weapon", "plasma weapons", "laser weapon", "laser weapons",
                "hologram", "holograms", "terraform", "terraforming", "orbital station", "space station",
                "高科技", "科幻", "星际", "星舰", "赛博", "神经接口", "量子", "纳米", "机器人",
                "人工智能", "未来科技", "曲速", "超光速"),
            Field(ProfileRuleFields.Technology, "低技术（中世纪／封建）", 20,
                "low-tech", "low tech", "lowtech", "low technology", "pre-industrial", "preindustrial",
                "pre industrial", "medieval", "middle ages", "medieval era", "feudal", "feudalism",
                "knight", "knights", "manor", "manors", "fief", "fiefs", "vassal", "vassals",
                "castle", "castles", "blacksmith", "smithy", "longbow", "crossbow", "crossbows",
                "pikeman", "pikemen", "trebuchet", "catapult", "siege", "crusade", "crusades",
                "chivalry", "heraldry", "sword", "swords", "shield", "shields",
                "medieval weapon", "medieval weapons",
                "中世纪", "骑士", "领主", "庄园", "封地", "封建", "冷兵器", "城堡"),
            Field(ProfileRuleFields.Technology, "工业时代技术（蒸汽／机械化）", 50,
                "industrial", "industrialization", "industrialisation", "industrial revolution",
                "industrial age", "steampunk", "steam-powered", "steam powered", "steam power",
                "steam engine", "steam engines", "factory", "factories", "foundry", "foundries",
                "locomotive", "locomotives", "railway", "railways", "railroad", "railroads",
                "mechanized", "mechanised", "assembly line", "mass production", "victorian",
                "coal power", "coal-powered", "smelter", "smelters", "clockwork", "gearworks",
                "textile mill", "工业", "蒸汽朋克", "蒸汽机", "工厂", "铁路", "机械化", "维多利亚"),
            Field(ProfileRuleFields.Technology, "近现代技术（现代武器／工业社会）", 60,
                "modern", "modern-day", "modern day", "contemporary", "present-day", "present day",
                "21st century", "20th century", "twentieth century", "twenty-first century",
                "world war", "ww1", "ww2", "wwi", "wwii", "cold war", "modern warfare",
                "modern military", "modern weapons", "assault rifle", "assault rifles",
                "sniper rifle", "sniper rifles", "firearm", "firearms", "handgun", "handguns",
                "special forces", "swat", "police", "helicopter", "helicopters",
                "battle tank", "battle tanks", "armored vehicle", "armored vehicles",
                "armoured vehicle", "armoured vehicles", "smartphone", "smartphones", "internet",
                "hacker", "hackers", "现代", "当代", "近现代", "一战", "二战", "世界大战", "冷战",
                "现代战争", "枪械", "步枪", "狙击枪", "特种部队", "特警", "警察", "直升机",
                "坦克", "装甲车", "智能手机", "互联网"),

            // ---------------- HistoricalEra ----------------
            Field(ProfileRuleFields.Era, "未来星际时代", 10,
                "sci-fi", "scifi", "science fiction", "futuristic", "starship", "starships",
                "interstellar", "galactic", "galaxy", "far future", "distant future",
                "future technology", "future warfare", "star age", "space age", "cyberpunk",
                "科幻", "星际", "星舰", "未来", "太空时代"),
            Field(ProfileRuleFields.Era, "中世纪", 20,
                "medieval", "mediaeval", "middle ages", "feudal", "feudalism", "knight", "knights",
                "manor", "manors", "fief", "fiefs", "chivalry", "crusade", "crusades",
                "lord", "lords", "vassal", "vassals", "serf", "serfs", "medieval era",
                "中世纪", "骑士", "领主", "庄园", "封地", "封建"),
            Field(ProfileRuleFields.Era, "架空奇幻时代（无明确历史年代）", 30,
                "fantasy", "high fantasy", "dark fantasy", "low fantasy", "magic", "magical",
                "mage", "mages", "wizard", "wizards", "sorcery", "dragon", "dragons",
                "elf", "elves", "elven", "dwarf", "dwarves", "dwarven", "arcane",
                "mythical", "mythology", "奇幻", "魔法", "巫师", "巨龙", "精灵", "矮人"),
            Field(ProfileRuleFields.Era, "工业革命时期（约 18–19 世纪）", 50,
                "industrial", "industrialization", "industrialisation", "industrial revolution",
                "industrial age", "steampunk", "victorian", "victorian era", "steam engine",
                "locomotive", "railway", "factory", "factories",
                "工业革命", "工业时代", "蒸汽朋克", "维多利亚"),
            Field(ProfileRuleFields.Era, "近现代（20–21 世纪）", 60,
                "modern", "modern-day", "modern day", "contemporary", "present-day", "present day",
                "21st century", "20th century", "twentieth century", "twenty-first century",
                "world war", "ww1", "ww2", "wwi", "wwii", "cold war",
                "现代", "当代", "近现代", "世界大战", "冷战"),
            Field(ProfileRuleFields.Era, "灾后废土时代", 70,
                "post-apocalyptic", "post apocalyptic", "postapocalyptic", "post-apocalypse",
                "post apocalypse", "wasteland", "wastelands", "after the apocalypse",
                "nuclear apocalypse", "nuclear winter", "fallout", "apocalypse", "apocalyptic",
                "end of the world", "废土", "末世", "末日", "后启示录", "核冬天"),

            // ---------------- WorldSetting ----------------
            Field(ProfileRuleFields.World, "星际／未来科幻世界", 10,
                "sci-fi", "scifi", "science fiction", "starship", "starships", "spaceship",
                "spaceships", "spacecraft", "interstellar", "galactic", "galaxy", "star system",
                "orbital", "space station", "space colony", "space colonies", "cyberpunk",
                "futuristic", "future world", "far future", "科幻", "星际", "星舰", "太空",
                "宇宙", "赛博朋克", "未来世界"),
            Field(ProfileRuleFields.World, "中世纪封建领地", 20,
                "medieval", "mediaeval", "middle ages", "feudal", "feudalism", "knight", "knights",
                "manor", "manors", "fief", "fiefs", "castle", "castles", "kingdom", "kingdoms",
                "throne", "crusade", "crusades", "medieval world", "medieval setting",
                "中世纪", "骑士", "领主", "庄园", "封地", "封建", "王国", "城堡"),
            Field(ProfileRuleFields.World, "魔法奇幻世界", 30,
                "fantasy", "high fantasy", "magic", "magical", "spell", "spells", "mage", "mages",
                "wizard", "wizards", "dragon", "dragons", "elf", "elves", "dwarves", "arcane",
                "mythical", "mythology", "奇幻", "魔法", "法术", "巫师", "巨龙", "精灵", "矮人"),
            Field(ProfileRuleFields.World, "恐怖／黑暗超自然世界", 40,
                "horror", "cosmic horror", "lovecraft", "lovecraftian", "eldritch", "cthulhu",
                "occult", "cult", "cults", "cultist", "cultists", "zombie", "zombies", "haunted",
                "paranormal", "supernatural", "nightmare", "nightmares", "dark fantasy", "grimdark",
                "恐怖", "克苏鲁", "邪教", "惊悚", "僵尸", "亡灵", "幽灵", "超自然", "噩梦"),
            Field(ProfileRuleFields.World, "工业革命时期的世界", 50,
                "industrial revolution", "industrial age", "industrial", "steampunk", "victorian",
                "factory", "factories", "railway", "railroads",
                "工业革命", "工业时代", "蒸汽朋克", "维多利亚", "工厂", "铁路"),
            Field(ProfileRuleFields.World, "近现代现实世界", 60,
                "modern", "modern-day", "modern day", "contemporary", "present-day", "present day",
                "21st century", "20th century", "world war", "modern warfare", "police", "swat",
                "metropolis", "megacity", "corporation", "corporations", "urban", "city",
                "现代", "当代", "近现代", "世界大战", "都市", "城市", "警察"),
            Field(ProfileRuleFields.World, "末世废土", 70,
                "post-apocalyptic", "post apocalyptic", "wasteland", "wastelands", "nuclear winter",
                "apocalypse", "apocalyptic", "fallout", "ruined city", "ruined cities",
                "end of the world", "废土", "末世", "末日", "后启示录", "核冬天"),

            // ---------------- SocialStructure ----------------
            Field(ProfileRuleFields.Social, "未来／星际社会结构（以原文为准）", 10,
                "galactic federation", "star empire", "interstellar empire", "galactic empire",
                "megacorporation", "megacorporations", "megacorp", "megacorps", "cyberpunk",
                "dystopia", "dystopian", "space colony", "space colonies", "star nation",
                "星际帝国", "银河帝国", "巨型企业", "赛博朋克", "反乌托邦"),
            Field(ProfileRuleFields.Social, "封建等级制度（领主／封臣／农奴）", 20,
                "feudal", "feudalism", "fief", "fiefs", "vassal", "vassals", "liege", "lord", "lords",
                "manor", "manors", "serf", "serfs", "peasant", "peasants", "nobility", "noble",
                "nobles", "monarch", "monarchy", "king", "kings", "queen", "queens", "throne",
                "chivalry", "knight", "knights", "heraldry", "baron", "barony", "duke", "duchy",
                "封建", "领主", "封臣", "农奴", "庄园", "封地", "等级制度", "骑士", "贵族",
                "国王", "王权"),
            Field(ProfileRuleFields.Social, "工业社会结构（工人／工厂体系）", 50,
                "industrial society", "industrial working class", "working class", "factory workers",
                "labor union", "labour union", "trade union", "labor unions", "labour unions",
                "victorian society", "工业社会", "工人阶级", "工会", "工厂工人"),
            Field(ProfileRuleFields.Social, "近现代社会结构（以原文为准）", 60,
                "modern society", "modern-day society", "contemporary society", "modern world",
                "urban society", "civil society", "现代社会", "近现代社会", "当代社会"),
            Field(ProfileRuleFields.Social, "废土幸存者社群（以原文为准）", 70,
                "wasteland survivors", "survivor camp", "survivor camps", "raider gang", "raider gangs",
                "废土幸存者", "幸存者营地", "掠夺者帮派"),

            // ---------------- MilitarySystem ----------------
            Field(ProfileRuleFields.Military, "未来／星际军事体系（以原文为准）", 10,
                "starship", "starships", "space fleet", "star fleet", "battle fleet",
                "orbital bombardment", "orbital drop", "power armor", "powered armor",
                "power armour", "powered armour", "mech", "mechs", "mech suit", "mech suits",
                "plasma weapon", "plasma weapons", "laser weapon", "laser weapons",
                "laser rifle", "laser rifles", "energy weapon", "energy weapons", "railgun", "railguns",
                "星际舰队", "太空舰队", "轨道轰炸", "动力装甲", "能量武器", "激光武器", "等离子武器", "机甲"),
            Field(ProfileRuleFields.Military, "骑士与封建征召军制", 20,
                "knight", "knights", "chivalry", "knightly", "feudal levy", "feudal army",
                "levy", "levies", "longbow", "longbows", "crossbow", "crossbows", "pikeman",
                "pikemen", "man-at-arms", "men-at-arms", "crusade", "crusades", "crusader",
                "crusaders", "castle", "castles", "siege", "sieges", "catapult", "trebuchet",
                "heraldry", "medieval warfare", "medieval army",
                "中世纪军队", "骑士团", "十字军", "封建征召", "冷兵器", "攻城", "弩手", "长弓手"),
            Field(ProfileRuleFields.Military, "工业时代军事体系（以原文为准）", 50,
                "industrial warfare", "trench warfare", "world war i", "railway gun", "ironclad",
                "ironclads", "工业战争", "堑壕战", "铁甲舰"),
            Field(ProfileRuleFields.Military, "近现代军事体系（以原文为准）", 60,
                "modern warfare", "modern military", "world war", "ww1", "ww2", "wwi", "wwii",
                "assault rifle", "assault rifles", "sniper rifle", "sniper rifles", "special forces",
                "swat", "battle tank", "battle tanks", "armored vehicle", "armored vehicles",
                "armoured vehicle", "armoured vehicles", "helicopter", "helicopters", "firearms",
                "现代战争", "现代军队", "世界大战", "特种部队", "步枪", "狙击枪", "坦克",
                "装甲车", "直升机"),
            Field(ProfileRuleFields.Military, "废土武装／掠夺者武装（以原文为准）", 70,
                "raider gang", "raider gangs", "raiders", "wasteland raiders", "scavenger gang",
                "scavenger gangs", "废土掠夺者", "掠夺者帮派", "拾荒者武装"),

            // ---------------- ReligiousSystem ----------------
            Field(ProfileRuleFields.Religion, "未来信仰／机器崇拜（以原文为准）", 10,
                "machine god", "machine cult", "cult of the machine", "tech-priest",
                "tech-priesthood", "机械神教", "机器神", "技术神甫"),
            Field(ProfileRuleFields.Religion, "教会与信仰体系（以原文为准）", 20,
                "church", "churches", "cathedral", "cathedrals", "catholic", "catholicism",
                "christian", "christianity", "monastery", "monasteries", "monk", "monks",
                "priest", "priests", "bishop", "bishops", "pope", "papacy", "crusade", "crusades",
                "inquisition", "heresy", "faith", "religion", "religious", "temple", "temples",
                "god", "gods", "divine", "sacred", "ritual", "rituals",
                "教会", "教堂", "大教堂", "天主教", "基督教", "修道院", "修士", "牧师", "主教",
                "教皇", "宗教", "信仰", "异端", "宗教裁判所"),
            Field(ProfileRuleFields.Religion, "奇幻宗教／神祇体系（以原文为准）", 30,
                "temple", "temples", "god", "gods", "goddess", "goddesses", "divine", "priest",
                "priests", "priestess", "cleric", "clerics", "paladin", "paladins", "religion",
                "faith", "shrine", "shrines", "altar", "altars", "mythology",
                "神祇", "神明", "神殿", "神庙", "牧师", "祭司", "圣骑士", "宗教", "信仰"),
            Field(ProfileRuleFields.Religion, "邪教／神秘崇拜体系（以原文为准）", 40,
                "cult", "cults", "cultist", "cultists", "occult", "occultism", "ritual", "rituals",
                "eldritch", "cthulhu", "lovecraftian", "demon", "demons", "demonic",
                "devil worship", "邪教", "邪教徒", "神秘崇拜", "仪式", "恶魔", "克苏鲁")
        };

        /// <summary>MajorConcepts 词表：命中即加入概念（按定义顺序输出，去重）。</summary>
        public static readonly IReadOnlyList<ProfileConceptRule> ConceptRules = new ProfileConceptRule[]
        {
            Concept("Neural Interface",
                "neural interface", "neural interfaces", "neural implant", "neural implants",
                "neural link", "neural links", "neural lace", "neural jack", "脑机接口", "神经接口"),
            Concept("Neural", "neural", "neural network", "neural networks"),
            Concept("Quantum", "quantum", "quantum computing", "quantum computer", "qubit", "qubits", "量子", "量子计算"),
            Concept("Cybernetics",
                "cybernetic", "cybernetics", "cyborg", "cyborgs", "bionic", "bionics",
                "cyberware", "赛博格", "义体", "仿生"),
            Concept("Starship", "starship", "starships", "spaceship", "spaceships", "spacecraft", "voidship", "星舰", "宇宙飞船", "太空船"),
            Concept("Nanotechnology", "nanite", "nanites", "nanotechnology", "nanobot", "nanobots", "nanomachine", "nanomachines", "纳米", "纳米机器人"),
            Concept("Robotics", "robot", "robots", "robotics", "android", "androids", "机器人", "仿生人"),
            Concept("Artificial Intelligence", "artificial intelligence", "machine intelligence", "sentient ai", "ai core", "ai persona", "人工智能"),
            Concept("FTL Travel", "ftl", "warp drive", "warp travel", "hyperspace", "超光速", "曲速", "跃迁引擎"),
            Concept("Knight", "knight", "knights", "knightly", "chivalry", "骑士", "骑士团"),
            Concept("Feudalism", "feudal", "feudalism", "fief", "fiefs", "vassal", "vassals", "liege", "封建", "封臣", "封地"),
            Concept("Lord", "lord", "lords", "领主"),
            Concept("Manor", "manor", "manors", "庄园"),
            Concept("Magic", "magic", "magical", "spell", "spells", "spellcasting", "sorcery", "wizard", "wizards", "mage", "mages", "魔法", "法术", "巫师"),
            Concept("Alchemy", "alchemy", "alchemist", "alchemists", "potion", "potions", "炼金", "药水"),
            Concept("Dragon", "dragon", "dragons", "巨龙", "龙族"),
            Concept("Eldritch Horror", "eldritch", "lovecraftian", "cthulhu", "cosmic horror", "克苏鲁"),
            Concept("Cult", "cult", "cults", "cultist", "cultists", "邪教", "邪教徒"),
            Concept("Zombie", "zombie", "zombies", "undead", "僵尸", "丧尸", "亡灵"),
            Concept("Mutation", "mutation", "mutations", "mutated", "mutant", "mutants", "变异", "变种"),
            Concept("Steampunk", "steampunk", "蒸汽朋克"),
            Concept("Industry", "industrial", "industrialization", "factory", "factories", "foundry", "工业", "工业化", "工厂"),
            Concept("Modern Warfare", "modern warfare", "world war", "ww1", "ww2", "world war ii", "assault rifle", "special forces", "现代战争", "世界大战", "特种部队"),
            Concept("Megacorporation", "megacorp", "megacorps", "megacorporation", "megacorporations", "巨型企业", "超级企业"),
            Concept("Post-Apocalypse", "post-apocalyptic", "post apocalyptic", "wasteland", "wastelands", "apocalypse", "apocalyptic", "废土", "末世", "末日", "后启示录")
        };

        /// <summary>按字段取规则来源名（用于 SourceMetadata）。</summary>
        public static string GetFieldSource(string field)
        {
            if (string.Equals(field, ProfileRuleFields.Technology, StringComparison.Ordinal)) return ProfileRuleSources.Technology;
            if (string.Equals(field, ProfileRuleFields.Era, StringComparison.Ordinal)) return ProfileRuleSources.Era;
            if (string.Equals(field, ProfileRuleFields.World, StringComparison.Ordinal)) return ProfileRuleSources.World;
            if (string.Equals(field, ProfileRuleFields.Social, StringComparison.Ordinal)) return ProfileRuleSources.Social;
            if (string.Equals(field, ProfileRuleFields.Military, StringComparison.Ordinal)) return ProfileRuleSources.Military;
            if (string.Equals(field, ProfileRuleFields.Religion, StringComparison.Ordinal)) return ProfileRuleSources.Religion;
            return "";
        }

        private static ProfileGenreRule Genre(string genre, int priority, params string[] keywords)
        {
            return new ProfileGenreRule { Genre = genre, Priority = priority, Keywords = keywords };
        }

        private static ProfileFieldRule Field(string field, string value, int priority, params string[] keywords)
        {
            return new ProfileFieldRule { Field = field, Value = value, Priority = priority, Keywords = keywords };
        }

        private static ProfileConceptRule Concept(string concept, params string[] keywords)
        {
            return new ProfileConceptRule { Concept = concept, Keywords = keywords };
        }
    }
}
