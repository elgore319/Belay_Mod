## Crew 0.9.8

**Protocol change (belay-48):** everyone in a lobby needs 0.9.8.

- **Teammates hold items the right way round.** Hammers (every kind) were often held head down, because the mod guessed which end was heavy from a box around the model. It now reads each item's real shape. Also fixed: spears point up, the flashlight's lamp faces forward, the crossbow and cryogun are full size and held like guns, the entity scanner is carried by its handle, scissors are held by the loops, the pill bottle and milk stand upright, and the EVA glove is worn over the hand.
- **Shortcuts stay shut until the team votes for them.** Before, a shortcut nobody had voted on could be opened by one player walking in, pulling a lever or using a fissure. Now every undecided shortcut is held shut on every PC until the team picks it. Levels with a shortcut but no terminal get a vote terminal next to it, and terminals show your vote and let you change it.
- **Less lag in the Nest.** Flying enemies copied from the host (myzonts, bloodbugs, drones) no longer fight the sync every physics step on other players' PCs, which caused stutter and thousands of log warnings.
