"""The map maker's Python steps. run.py drives them; docs/mapgen_guide.md explains them.

land/      coast, heights, rivers and ground from one seed
roads      stopping places, roads and trails (planner finds the routes)
world      the world folder, guo.world/1: names only, no tile numbers
(MapGen/)  the C# step that turns a world folder into map files
bridges    decks, rails and stairs over the spans the roads cross
check      repairs road edges and reports bad tiles, broken edges and bridges
"""
