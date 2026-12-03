## Not Alone 0.9.1

Fixes for problems that could end a co-op run, mostly around the map loading and unloading as players spread out. Everyone should update.

- **Teammates further down no longer lose the map under them.** Each game used to clear away levels well below its own player, so for players up ahead, teammates lower down were standing over nothing. Reviving or watching them there dropped you into the void. Levels with a teammate in them now stay loaded until they climb on.
- **Falling behind the team no longer locks you out.** Elevators, room triggers and the Core mass walls kept waiting for teammates who had already gone past them, so anyone behind (after a rejoin or a lag dropout) could never ride on.
- **A revive where the map is missing on your end puts you at the nearest level** instead of the void.
- **The run no longer ends early when a teammate goes quiet.** If everyone else was down, a long load or network hitch of about 18 seconds on the last living player ended the run. It now waits up to a minute.
- **Joining a run in progress catches you up to the team even in deep runs**, including past elevators and interludes.
