"""The parts catalogue: every swappable piece of a building, by name.

Structure (walls, roof, floors, foundation, stairs) is GUO kit material: a style key the kit builds with
(data/roofs.json adds roof and floor materials to GUO's four wall styles). Furniture, hearths,
signs, chimneys and yard pieces are this generator's own, as stock UO art ids with the offsets stock buildings use
(the GUO decor DB's furniture groups: tavern tables #725/#727, bar #726, beds #110/#11, forge #1273,
anvil #1272; hearths and signs read from the Classic client's Felucca statics and ModernUO's signs.cfg).

UO art shows only the south and east faces of a piece, so a piece that stands against a wall is drawn for a
north or west wall. Every group below is written for both: `N` (against a wall to its north: dx runs east along
the wall, dy away from it) and `W` (against a wall to its west: dx away from it, dy runs south along it). A
building turned to any facing still has north and west walls in every room, so furnishing never needs art that
does not exist.
"""

# --- structure: GUO kit materials (style keys) ------------------------------------------------------------
WALLS = {"plaster": "plaster_tile", "stone": "stone_tile", "log": "log_thatch", "sandstone": "sandstone_tile"}
ROOFS = {"tile": "roof_tile", "slate": "roof_slate", "shingle": "roof_shingle", "thatch": "roof_thatch",
         "tent": "roof_tent"}
FLOORS = {"boards": "floor_boards", "pavers": "floor_pavers", "flagstone": "floor_flagstone",
          "cobble": "floor_cobble", "sandstone": "floor_sandstone"}
STAIRS = {"wood": "plaster_tile", "stone": "stone_tile", "log": "log_thatch", "sandstone": "sandstone_tile"}
FOUNDATIONS = {"stone": "stone_tile", "plaster": "plaster_tile", "log": "log_thatch", "sandstone": "sandstone_tile",
               "none": None}
ROOF_STYLES = ("gable", "hip", "flat")
DOOR_KINDS = {"plaster_tile": ["wood"], "stone_tile": ["wood", "metal"], "log_thatch": ["wood"],
              "sandstone_tile": ["metal"]}

# --- furniture groups --------------------------------------------------------------------------------------
# (item, dx, dy, dz): see the module docstring for the N and W frames.
GROUPS = {
    "bed": {"N": [(0xA66, 0, 0, 0), (0xA68, 0, 1, 0)], "W": [(0xA69, 0, 0, 0), (0xA6B, 1, 0, 0)]},          # #701, #1071
    "canopy_bed": {"N": [(0xA83, 0, 0, 0), (0xA82, 1, 0, 0), (0xA7F, 0, 1, 0), (0xA7E, 1, 1, 0)], "W": [(0xA7D, 0, 0, 0), (0xA7C, 0, 1, 0), (0xA79, 1, 0, 0), (0xA78, 1, 1, 0)]},  # #1464, #1049
    "shelf": {"N": [(0xA9D, 0, 0, 0)], "W": [(0xA9E, 0, 0, 0)]},
    "bookcase": {"N": [(0xA97, 0, 0, 0), (0xA98, 1, 0, 0)], "W": [(0xA9A, 0, 0, 0), (0xA99, 0, 1, 0)]},
    "kegs": {"N": [(0x1AD6, 0, 0, 0), (0xE7F, 1, 0, 0)], "W": [(0x1AD6, 0, 0, 0), (0xE7F, 0, 1, 0)]},
    "washstand": {"N": [(0xB7D, 0, 0, 0), (0x1008, 0, 0, 4)], "W": [(0xB7D, 0, 0, 0), (0x1008, 0, 0, 4)]},
    "desk": {"N": [(0xB4A, 0, 0, 0), (0xB59, 0, 1, 0)], "W": [(0xB49, 0, 0, 0), (0xB58, 1, 0, 0)]},          # the writer looks at the wall
    "strongbox": {"N": [(0xE7C, 0, 0, 0), (0xE80, 0, 0, 5)], "W": [(0x9AB, 0, 0, 0), (0xE80, 0, 0, 5)]},
    "butte": {"N": [(0x100A, 0, 0, 0)], "W": [(0x100B, 0, 0, 0)]},
    "alchemy": {"N": [(0xB7D, 0, 0, 0), (0x974, 1, 0, 0), (0xE9B, 0, 0, 4)], "W": [(0xB7D, 0, 0, 0), (0x974, 0, 1, 0), (0xE9B, 0, 0, 4)]},
    "logs": {"N": [(0x1BDE, 0, 0, 0), (0xDE1, 0, 0, 3)], "W": [(0x1BDF, 0, 0, 0), (0xDE1, 0, 0, 3)]},
    "drawers": {"N": [(0xA2C, 0, 0, 0)], "W": [(0xA34, 0, 0, 0)]},
    "armoire": {"N": [(0xA4F, 0, 0, 0)], "W": [(0xA53, 0, 0, 0)]},
    # a glazed display case: a wooden base under a glass frame
    "display": {"N": [(0xB07, 0, 0, 0), (0xB0B, 0, 0, 3)], "W": [(0xB07, 0, 0, 0), (0xB0B, 0, 0, 3)]},
    "clock": {"N": [(0x104B, 0, 0, 0)], "W": [(0x104C, 0, 0, 0)]},
    "oven": {"N": [(0x461, 0, 0, 0)], "W": [(0x46F, 0, 0, 0)]},
    "armor_stand": {"N": [(0x1508, 0, 0, 0)], "W": [(0x1509, 0, 0, 0)]},
    "carcass": {"N": [(0x1871, 0, 0, 0)], "W": [(0x1872, 0, 0, 0)]},
    "loom": {"N": [(0x1060, 0, 0, 0), (0x1061, 1, 0, 0)], "W": [(0x105F, 0, 0, 0), (0x1062, 0, 1, 0)]},
    "chest": {"N": [(0xE43, 0, 0, 0)], "W": [(0xE42, 0, 0, 0)]},
    "barrels": {"N": [(0xE77, 0, 0, 0), (0xE7F, 1, 0, 0)], "W": [(0xE77, 0, 0, 0), (0xE7F, 0, 1, 0)]},
    "water_barrel": {"N": [(0x154D, 0, 0, 0)], "W": [(0x154D, 0, 0, 0)]},
    "crates": {"N": [(0xE3D, 0, 0, 0), (0xE3C, 1, 0, 0)], "W": [(0xE3D, 0, 0, 0), (0xE3C, 0, 1, 0)]},
    "candelabra": {"N": [(0xB26, 0, 0, 0)], "W": [(0xB26, 0, 0, 0)]},
    "nightstand": {"N": [(0xB7D, 0, 0, 0), (0xA28, 0, 0, 6)], "W": [(0xB7D, 0, 0, 0), (0xA28, 0, 0, 6)]},
    "forge": {"N": [(0x197A, 0, 0, 0), (0x197E, 1, 0, 0), (0x1982, 2, 0, 0)],
              "W": [(0x197A, 0, 0, 0), (0x197E, 1, 0, 0), (0x1982, 2, 0, 0)]},
    "anvil": {"N": [(0xFAF, 0, 0, 0), (0xFB5, 1, 0, 0), (0xFBB, 2, 0, 0)],
              "W": [(0xFB0, 0, 0, 0), (0xFB4, 0, 1, 0), (0xFBB, 0, 2, 0)]},
    "trough": {"N": [(0xB43, 0, 0, 0), (0xB44, 1, 0, 0)], "W": [(0xB41, 0, 0, 0), (0xB42, 0, 1, 0)]},
    "net": {"N": [(0x1EA5, 0, 0, 0)], "W": [(0x1EA6, 0, 0, 0)]},
    "oars": {"N": [(0x1E2A, 0, 0, 0)], "W": [(0x1E2B, 0, 0, 0)]},
    "hide": {"N": [(0x107A, 0, 0, 0)], "W": [(0x1069, 0, 0, 0)]},
    "stove": {"N": [(0x2DDB, 0, 0, 0)], "W": [(0x2DDC, 0, 0, 0)]},
    "vat": {"N": [(0x14D7, 0, 0, 0)], "W": [(0x14D7, 0, 0, 0)]},
    "screen": {"N": [(0x24CC, 0, 0, 0)], "W": [(0x24CB, 0, 0, 0)]},
    "ore": {"N": [(0x19B7, 0, 0, 0), (0x19B9, 1, 0, 0)], "W": [(0x19B7, 0, 0, 0), (0x19B9, 0, 1, 0)]},
}
# hung on a wall (stock placements; they claim no floor): (item, dz)
WALL_HUNG = {
    "painting": {"N": [(0xEA0, 0), (0xEA3, 0), (0xEA6, 0), (0xEA7, 0)], "W": [(0xEA4, 0), (0xEA5, 0)]},
    "torch": {"N": [(0xA0C, 13)], "W": [(0xA07, 14)]},
    "sconce": {"N": [(0xA02, 13)], "W": [(0x9FD, 12)]},
    "weapons": {"N": [(0x1565, 0)], "W": [(0x1566, 0)]},
    "banner": {"N": [(0x158A, 0)], "W": [(0x1586, 0)]},
    "board": {"N": [(0x1E5E, 0)], "W": [(0x1E5F, 0)]},
    "shield": {"N": [(0x156C, 0), (0x156E, 0), (0x1570, 0)], "W": [(0x156D, 0), (0x156F, 0), (0x1571, 0)]},
}
# the other half of a hung piece that stock always hangs as a pair: item -> (partner, dx, dy)
HUNG_PAIR = {0x1565: (0x1564, -1, 0), 0x1566: (0x1567, 0, -1)}
# freestanding groups: (item, dx, dy, dz), dx east, dy south
TABLE_NS = [(0xB60, 0, 0, 0), (0xB61, 0, 1, 0), (0xB5F, 0, 2, 0),
            (0xB76, 1, 0, 0), (0xB7A, 1, 1, 0), (0xB75, 1, 2, 0),
            (0xB60, 2, 0, 0), (0xB61, 2, 1, 0), (0xB5F, 2, 2, 0)]
TABLE_EW = [(0xB2D, 0, 0, 0), (0xB2D, 1, 0, 0), (0xB2D, 2, 0, 0),
            (0xB7F, 0, 1, 0), (0xB80, 1, 1, 0), (0xB7E, 2, 1, 0),
            (0xB2D, 0, 2, 0), (0xB2D, 1, 2, 0), (0xB2D, 2, 2, 0)]
# a small table with a chair on each side (chairs read from stock groups #39, #131, #280: back to the table's side)
TABLE_SMALL = [(0xB7D, 1, 1, 0), (0xB57, 1, 0, 0), (0xB5A, 0, 1, 0), (0xB58, 2, 1, 0), (0xB59, 1, 2, 0)]
TABLE_TOPS = [0xFFF, 0x1001, 0x9D7, 0x99F, 0x9C7, 0xFA7, 0x103B, 0x97D, 0x9C9, 0xB1A, 0x99A, 0x9D6]  # z + 4 on a table
TABLE_CELLS = {"ns": [(1, 0), (1, 1), (1, 2)], "ew": [(0, 1), (1, 1), (2, 1)], "small": [(1, 1)], "low": [(1, 1)], "round": [(1, 1)]}
STOOL = 0xB5E
# which way a sitter looks, by the clients' own seat table (ChairTable.cs); benches and stools seat people any way they turn
SEAT_LOOKS = {0xB57: "S", 0xB4F: "S", 0xB53: "S", 0xB32: "S", 0xB56: "E", 0xB5A: "E", 0xB2F: "E", 0xB4E: "E", 0xB52: "E", 0xB33: "E",
              0xB59: "N", 0xB31: "N", 0xB50: "N", 0xB58: "W", 0xB30: "W", 0xB51: "W"}
CHAIR = {"S": 0xB57, "E": 0xB5A}  # a chair whose sitter looks south (its back to the north) or east
RUGS = [0xAA9, 0xAB3]
# a low table with a cushion on each side, a round one with four stools
TABLE_LOW = [(0x2819, 1, 1, 0), (0x13A4, 1, 0, 0), (0x13A5, 0, 1, 0), (0x13A6, 2, 1, 0), (0x13A4, 1, 2, 0)]
TABLE_ROUND = [(0x11D6, 1, 1, 0), (0xB5E, 1, 0, 0), (0xB5E, 0, 1, 0), (0xB5E, 2, 1, 0), (0xB5E, 1, 2, 0)]
TABLE_LIFT = {"low": 4, "round": 5}      # how high its goods stand, when not 4
# bar counter: the side customers stand on decides the piece. Stock bars (#726, #931) show their fronts south
# and east (the faces the client draws); a counter seen from its back is the plain piece.
COUNTER = {"E": [0xB3F], "S": [0xB40], "W": [0xB3D], "N": [0xB3E]}
BAR_GOODS = [0xFFF, 0x1001, 0x1000, 0x99F, 0x9C7]  # on the counter, z + 6
BACK_BAR = ["barrels", "crates", "water_barrel"]

# --- hearths and chimneys ----------------------------------------------------------------------------------
# grey stone fireplace against a north wall (0x8DF + 0x8DE) or a west wall (0x8DB + 0x8DA), 26 high; the
# chimney tops (16 high) stand 26 over the hearth's floor in stock Britannia and stack to clear a roof.
HEARTHS = {
    "stone": {"N": {"fire": [(0x8DF, 0, 0), (0x8DE, 1, 0)], "flue": [(0x8DC, 0, 0), (0x8DD, 1, 0)]},
              "W": {"fire": [(0x8DB, 0, 0), (0x8DA, 0, 1)], "flue": [(0x8D9, 0, 0), (0x8D8, 0, 1)]}},
}
HEARTH_HEIGHT, FLUE_HEIGHT = 26, 16

# --- signs ---------------------------------------------------------------------------------------------------
# A shop sign hangs from a post in the cell in front of a wall: with the wall to its north the even id and an
# east-west post, with the wall to its west the odd id and a north-south post (stock Britannia, signs.cfg).
SIGNS = {"bank": (0xC0C, 0xC0B), "tavern": (0xBC4, 0xBC3), "inn": (0xBB4, 0xBB3), "blacksmith": (0xBC8, 0xBC7),
         "provisioner": (0xBCC, 0xBCB), "healer": (0xBAC, 0xBAB), "bakery": (0xBA4, 0xBA3),
         "tailor": (0xBA6, 0xBA5), "stables": (0xBB8, 0xBB7), "armourer": (0xBC0, 0xBBF),
         "reagents": (0xBC6, 0xBC5), "customs": (0xBB2, 0xBB1), "mage": (0xBAE, 0xBAD), "bard": (0xBBC, 0xBBB),
         "warriors_guild": (0xC04, 0xC03), "mages_guild": (0xBE8, 0xBE7), "healers_guild": (0xBE6, 0xBE5),
         "bardic_guild": (0xBDC, 0xBDB), "archers_guild": (0xBF0, 0xBEF), "blacksmiths_guild": (0xBD8, 0xBD7),
         "tinkers_guild": (0xC02, 0xC01), "merchants_guild": (0xC0A, 0xC09), "thieves_guild": (0xBFC, 0xBFB),
         "theatre": (0xC0E, 0xC0D), "tinker": (0xBA8, 0xBA7), "butcher": (0xBAA, 0xBA9),
         "jeweler": (0xBC2, 0xBC1), "bowyer": (0xBCE, 0xBCD)}
SIGN_POSTS = {"wood": (0xB98, 0xB97), "metal": (0xBA0, 0xB9D)}

# --- yard ----------------------------------------------------------------------------------------------------
FENCES = {"wood": {"EW": 0x863, "NS": 0x864, "NW": 0x865, "SE": 0x862},
          "stone": {"EW": 0x1E9, "NS": 0x1EA, "NW": 0x1E8, "SE": 0x1EB}}
# yard fences are laid by fence.py (points in, stock joints and gates out); these are the names specs use for its
# sets. Stock never puts the 3-high stone wall round a garden (it is a castle parapet), so stone towns get low iron
# railings. FENCES above serves only furnish.py's stall dividers.
FENCE_SETS = {"wood": "cross", "stone": "iron_short", "iron": "iron_short", "rail": "rail", "board": "board", "hedge": "hedge_low"}
# gates are ModernUO server doors (closed art = base + 2 * facing), never statics: door art is impassable
GATES = {"wood": (0x839, "LightWoodGate"), "iron": (0x824, "IronGate")}
FURROWS = [0x9, 0xA, 0xB, 0xC, 0xD, 0xE, 0xF, 0x10, 0x11, 0x12, 0x13, 0x14, 0x15]
CROPS = {"cabbage": [0xC7B, 0xC7C], "lettuce": [0xC70, 0xC71], "carrot": [0xC76], "onion": [0xC6F],
         "turnip": [0xC61, 0xC62]}
LOGS = [0x1BDE, 0x1BDF, 0x1BE0, 0x1BE1, 0x1BE2]
KINDLING = 0xDE1
FLOWERS = [0xC84, 0xC85, 0xC8B, 0xC8C, 0xD29, 0xD2B]

# ModernUO door classes: closed art = base + 2 * facing (Doors.cs)
DOOR_BASES = [(0x675, "MetalDoor"), (0x685, "BarredMetalDoor"), (0x695, "RattanDoor"), (0x6A5, "DarkWoodDoor"),
              (0x6B5, "MediumWoodDoor"), (0x6C5, "MetalDoor2"), (0x6D5, "LightWoodDoor"), (0x6E5, "StrongWoodDoor"),
              (0x1FED, "BarredMetalDoor2"), (0x839, "LightWoodGate"), (0x824, "IronGate")]
DOOR_FACINGS = ["WestCW", "EastCCW", "WestCCW", "EastCW", "SouthCW", "NorthCCW", "SouthCCW", "NorthCW"]


def door_type(item):
    """(ModernUO type, facing) for a closed door art id, or None."""
    for base, name in DOOR_BASES:
        if base <= item < base + 16 and (item - base) % 2 == 0:
            return name, DOOR_FACINGS[(item - base) // 2]
    return None


def catalogue():
    """Every part name by slot, for `run.py parts` and the docs."""
    return {
        "walls": sorted(WALLS), "roof.material": sorted(ROOFS), "roof.style": list(ROOF_STYLES),
        "floors": sorted(FLOORS), "stairs": sorted(STAIRS), "foundation": sorted(FOUNDATIONS),
        "door": sorted({k for v in DOOR_KINDS.values() for k in v}), "furniture": sorted(GROUPS),
        "hearth": sorted(HEARTHS), "sign": sorted(SIGNS), "sign_post": sorted(SIGN_POSTS),
        "fence": sorted(FENCE_SETS), "gate": sorted(GATES), "crops": sorted(CROPS),
    }


COLUMNS = {"marble": 0x11B, "sandstone": 0x194, "stone": 0x77}
GOLD = [0xEED, 0xEEE, 0xEEF]

# freestanding pieces placed by recipes (one cell each, spaced over a room's open floor)
FREE = {"dummy": [0x1070, 0x1074], "pickpocket": [0x1E2C], "brazier": [0x19AA], "statue": [0x1224, 0x1226],
        "harp": [0xEB1], "music": [0xEB5, 0xE9C], "globe": [0x1047], "throne": [0xB32], "pedestal": [0x1223],
        "barrel": [0xE77, 0xE7F], "hay": [0xF34], "anvil_free": [0xFAF], "crystal": [0xE2D], "crate": [0xE3C, 0xE3D, 0xE3E, 0xE3F],
        "sack": [0x1039, 0x1045], "rope": [0x14F8, 0x14FA], "clock_parts": [0x104F, 0x1050, 0x104D, 0x104E],
        "bell": [0x1C12], "flour": [0x1039, 0x1045, 0x103A], "spinning": [0x1015, 0x1019], "dress_form": [0xEC6, 0xEC7],
        "gears": [0x1051, 0x1052, 0x1053, 0x1054, 0x105D, 0x105E, 0x1EB8], "shafts": [0x1024, 0x1025, 0x1BD1, 0x1BD2],
        "carcass": [0x1871, 0x1872], "gems": [0xF10, 0xF2F], "spellbook": [0xE3B, 0xEFA],
        "armor_stand": [0x1508, 0x1509, 0x1512, 0x1513]}

# market wares, one kind per stall or counter (fruit and vegetables, bolts and folded cloth, fish, bread and cheese, pots and jugs)
STALL_GOODS = {
    "produce": [0xC7B, 0xC7C, 0xC6A, 0xC6B, 0xC5C, 0xC74, 0x9D0, 0x993],
    "cloth": [0xF95, 0xF96, 0xF97, 0xF98, 0xF99, 0xF9A, 0x175D, 0x175F, 0x1761],
    "fish": [0x9CC, 0x9CD, 0x9CE, 0x9CF, 0x97A],
    "bread": [0x103B, 0x103C, 0x98C, 0x97E, 0x97C, 0x1039],
    "pottery": [0xB46, 0xB48, 0x9E0, 0x9E1, 0xFF6, 0x9D6, 0x9C8],
}
