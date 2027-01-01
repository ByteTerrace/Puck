# Rogue Squadron

Star Wars: Rogue Squadron (Nintendo 64, 1998): its simulation and its sound bit for bit, and its picture. It can be
played from the first screen to the last.
It is here to try the language, the compiler and the graphics on something large, and is not for a release. Nothing
outside of this folder depends on it. It follows the C of
[n64-rs-decomp](https://github.com/fzurita/n64-rs-decomp) at 266cfb8, whose [license](LICENSE) covers what is taken from it. The game's data is not here. Tours, the sound, and what compares either with
the original need a dump of the cartridge (USA, Rev A, as `.z64`) or a recording made with one.

| Module | What it has of the original |
|---|---|
| [Singles](singles.puck), [Doubles](doubles.puck) | `float` and `double`, worked out with whole numbers, so that a tick can use them |
| [Waves](waves.puck) | sine and cosine of the console's library |
| [Frames](frames.puck) | `math_lib.c`, `euler_math.c`: points, matrices, angles, quaternions |
| [Grounds](grounds.puck) | `terrain_collision.c`: height, normal and water of the ground, and what lies in the way |
| [Sights](sights.puck) | `world_load.c`: which tiles a camera sees, how fine each is, and how their sides fit together. Whether it sees a box (`spline_frustum.c`) |
| [Lights](lights.puck) | `tile_lighting.c`: the colours of the ground by sky, sun and lamps, some of which move |
| [Hulls](hulls.puck) | `model_collision.c`: what a way through the air meets of a model |
| [Curves](curves.puck) | `spline_frustum.c`: paths through points, and a camera that flies along one |
| [Poses](poses.puck) | `pose_math.c`: where a thing stands and looks |
| [Lenses](lenses.puck) | `math_lib.c`, `dl_renderer.c`: whether a camera sees a ball, how it projects, where the fog begins |
| [Textures](textures.puck), [Looks](looks.puck) | `coldtbl_tex.c`, `rsp_othermode.c`: every kind of texture, and how a material is drawn |
| [Scenes](scenes.puck) | `dl_renderer.c`, `coldtbl_tex.c`: what stands where, the light on it, and the order it is drawn in |
| [Crafts](crafts.puck) | `hob_model.c`: models of parts, their levels of detail and what is mounted on them |
| [Sprays](sprays.puck) | `particles.c`: smoke, sparks and dust |
| [Shines](shines.puck) | `craft_thruster_fx.c`, `shockwave_fx.c`: mirror shine, flames, lights seen from in front, trails and rings |
| [Shadows](shadows.puck) | `craft_shadow.c`: shadows that lie on the ground |
| [CraftFlights](craftflights.puck), [Helms](helms.puck) | `craft_common.c`, `craft_collide.c` and the nine crafts' own files: how a craft flies, what its stick does, and what it hits |
| [Guns](guns.puck), [Launchers](launchers.puck), [Shots](shots.puck) | `weapons*.c`, `hud_target.c`: how a craft aims and fires, its second weapon, and how lasers, bombs and missiles fly |
| [CraftCameras](craftcameras.puck) | `camera_core.c`: the views of the player, and what they show when a craft is lost |
| [Aims](aims.puck) | `ai_targeting.c`: whom the others go after, and when their guns fire |
| [FlightPaths](flightpaths.puck), [Strolls](strolls.puck), [Chases](chases.puck) | `ai_flight_path.c`: following a path, staying about a place, and going after the player past what is in the way |
| [Unzips](unzips.puck), [Cartridges](cartridges.puck) | the archives of the cartridge: finding a file by its name and unpacking it |
| [ModelFiles](modelfiles.puck) | `hob_model.c`, `coldtbl_tex.c`: the files of models and of their materials |
| [Levels](levels.puck), [Waters](waters.puck) | `world_load.c`, `world_water.c`, `level_config.c`: the ground of a level with its lamps, water and pictures, its haze, and how far one sees |
| [Rosters](rosters.puck) | what `worldobjects.c` and the files of the things load: which model each kind of thing has, and where each stands at first |
| [Skies](skies.puck) | `sky_weather.c`: the sky, suns and moons |
| [Mixers](mixers.puck) | `hw_init.c` and the program of the console's signal processor: 20 voices become sound, 192 samples at a time |
| [Banks](banks.puck) | `s_data.c`: the groups of sounds, their programs, keys, curves, samples and effects |
| [Instruments](instruments.puck) | `synth*.c`, `snd_*.c`: the small programs that each note runs, who gets a voice, and the volumes of all parts |
| [Songs](songs.puck) | `seq.c`: up to eight songs at a time, their patterns, loops, and one song going over into the next |
| [Emitters](emitters.puck) | `s_3d.c`: what sounds in space, how loud and high it is for whoever listens |
| [Studios](studios.puck), [Halls](halls.puck) | `stream_core.c`, `sound_bank.c`: all of these together, and what one level needs of them |
| [Speeches](speeches.puck), [Radios](radios.puck) | `gsm_audio_decode.c`, `speech_player.c`, `speech_mgr.c`: what is said, how it is unpacked, and in which order it comes |
| [Jukeboxes](jukeboxes.puck) | `songmgr.c`: which song a level plays, and when another one comes |
| [Tours](tours.puck) | a real level, drawn with its own ground, sky, water, models, song and sounds, to look at or to fly |
| [Stories](stories.puck), [Scripts](scripts.puck), [Missions](missions.puck), [SongPlaces](songplaces.puck) | `mission_script.c`, `level_load.c`, `soundboxes.c`: what a mission keeps in mind, what it can ask and do, how a level begins and ends, and where a song changes |
| MissionFest, MissionHoth and 18 more `mission*.puck` | `levels/*.c`: the mission of each level |
| [Radars](radars.puck), [Dials](dials.puck), [Seats](seats.puck) | `hud_craft_overlay.c`, `hud_target.c`, `cockpit.c`: the instruments over the picture, and the cockpit with its screens |
| [Phrases](phrases.puck), [Letters](letters.puck), [Captions](captions.puck), [PauseMenus](pausemenus.puck) | `string_table.c`, `fonts.c`, `subtitles.c`, `hud_craft_overlay.c`: the texts of the game, the letters they are written with, what the radio says in writing, and the menu of a level that waits |
| [Films](films.puck), [FilmScripts](filmscripts.puck), [Casts](casts.puck), [FilmSmokes](filmsmokes.puck), [FilmPictures](filmpictures.puck) | `cutscenes.c` and its films: the films before and after the levels |
| [Lobbies](lobbies.puck), [Sheets](sheets.puck), [Backdrops](backdrops.puck), [Jpegs](jpegs.puck), [Wipes](wipes.puck), [Flames](flames.puck) | `ui_*.c`, `f5jpeg.c`: what all menus share |
| [Notices](notices.puck), [Titles](titles.puck), [Menus](menus.puck), [Slots](slots.puck), [Wheels](wheels.puck), [Diagrams](diagrams.puck), [Elites](elites.puck), [Concerts](concerts.puck) | `title_frontend.c`: the first screen, the title with all its pages, the codes, the best, and the hall of music |
| [Crawls](crawls.puck), [Bridges](bridges.puck), [Bays](bays.puck), [Tallies](tallies.puck), [Rolls](rolls.puck) | `select_level.c`, `select_craft.c` and others: the story, the choice of a level and of a craft, what a flight came to, and the credits |
| [Saves](saves.puck), [Rounds](rounds.puck), [Campaigns](campaigns.puck), [Demos](demos.puck) | `save_*.c`, `main_frontend.c`, `game_loop.c`, `demo_controls.c`: what the game keeps, which screen, film or level comes next, and the flights that the title shows |
| [Easels](easels.puck), [Lounges](lounges.puck), [Overtures](overtures.puck) | the menus, drawn and heard |
| [Games](games.puck) | the whole game |
| [Hangars](hangars.puck), [Squadrons](squadrons.puck) | nothing: a made-up craft with its textures, and four of them in flight |
| [Flyover](flyover.puck) | a flight over made-up hills. The card draws the tiles as the console's graphics chip did, in the light of Lights |
| [Replay](replay.puck) | what the original has flown in its real levels, flown again and compared. A recording is not here, since it holds parts of the game's data |
| [Stock](stock.puck), [Vistas](vistas.puck) | what the original has read of its files, and what its camera has seen in real levels, compared with the port |
| [Soundings](soundings.puck), [Playbacks](playbacks.puck), [Recitals](recitals.puck) | the sound of a whole level asked for again as the original was asked, the mixer alone, and every message that is said, compared sample for sample |
| [Probes](probes.puck), [Trial](trial.puck) | the questions that the port and the [reference](reference/README.md) both answer |
| [Actors](actors.puck), [Stages](stages.puck), [Blasts](blasts.puck), [Bolts](bolts.puck), [Zones](zones.puck) | who is in a level, in which order each has its turn, and explosions, debris, shots and places that begin something |
| [Pilots](pilots.puck), [Minds](minds.puck), [Moves](moves.puck), [Commons](commons.puck), [Heads](heads.puck) | the player's craft, and what all others share: whom they go after, how they move, and what turns on them |
| [Ties](ties.puck), [Turrets](turrets.puck), [Buildings](buildings.puck), [Generators](generators.puck), [Reactors](reactors.puck), [Shields](shields.puck), [Items](items.puck) | TIE fighters, guns, buildings with what feeds shields and what makes power, the domes, and the bonuses that hide in the levels |
| [Tanks](tanks.puck), [Droids](droids.puck), [Dishes](dishes.puck), [Vehicles](vehicles.puck), [Boats](boats.puck), [Yachts](yachts.puck), [Shuttles](shuttles.puck), [Freighters](freighters.puck), [Trains](trains.puck), [Devastators](devastators.puck) | all that drives, hovers, floats, flies along a path, or eats a planet |
| [Walkers](walkers.puck), [Striders](striders.puck), [Soldiers](soldiers.puck), [Gaits](gaits.puck), [Scraps](scraps.puck), [Anchors](anchors.puck) | those with two legs and with four, those on foot, how they walk, what comes off them, and where a missile hits something large |
| [Wingmen](wingmen.puck), [Cables](cables.puck), [Towing](towing.puck), [PlayerWalkers](playerwalkers.puck) | the player's wingmen, the cable that ties an AT-AT up, and the level in which the player walks |
| [PathFiles](pathfiles.puck), [ThingGrids](thinggrids.puck) | the paths of a level with what is set off on them, and who comes into being once the player is near |
| [Battles](battles.puck) | a whole level in play |
| [Displays](displays.puck), [Clouds](clouds.puck), [Beacons](beacons.puck), [Flipbooks](flipbooks.puck), [Engines](engines.puck) | what is seen and heard of it: who is there, what flashes, burns and blinks, pictures that move, and how high an engine sounds |
| [Grips](grips.puck) | `demo_controls.c`: the controller, as a keyboard or a gamepad |
| [Rumbles](rumbles.puck) | `pad_event_daemon.c`: how the pad shakes |
| [Sorties](sorties.puck) | flies a recording of the original again, and compares everybody in it, the dice, the camera and each sound that begins, moves, bends or ends |
| [Screenings](screenings.puck), [Rehearsals](rehearsals.puck), [Recordings](recordings.puck) | the same for the films and the menus, and what all three share |
| [Itineraries](itineraries.puck), [Courses](courses.puck), [Prints](prints.puck) | Campaigns against the main loop of the original, a line for each part of the game that begins, and the pictures of the menus unpacked |

Several worlds share this folder, and a run names the modules of one of them:

    world() { ls src/temp/n64/000/*.puck | grep -vE '/(courses|flyover|games|itineraries|playbacks|prints|recitals|rehearsals|replay|screenings|sorties|soundings|stock|trial|vistas)\.puck'; echo src/temp/n64/000/$1.puck; }
    puckc run $(world games) --data rom=rogue.z64

plays the game. `--export written=book` keeps the book with the pilots and their medals, and `--data book=book` gives it
back. Words begin elsewhere:

    puckc run $(world games) --data rom=rogue.z64 --text "words=bridge"
    puckc run $(world games) --data rom=rogue.z64 --text "words=5 play"
    puckc run $(world games) --data rom=rogue.z64 --text "words=7 film after ywing"

The first begins with the choice of a level. `legal`, `title`, `story`, `hangar`, `tally`, `credits` and `concert` are
the other screens, and `level 5` and `craft 2` say for what. The second is one level by itself, here the sixth, without
any menus. The number goes from 0 to 20 in the game's own order: 10 has no ground, 19 is for the menus, and in 20 the
player walks. The third is a film, `before` or `after` a level. Without `play`, the camera goes round over the level.
More words after the number say more:

| Words | |
|---|---|
| `play` | The level is flown, with its mission. `plain` leaves the mission out. |
| `better` | The craft has all that makes its weapons and shields better. |
| `xwing`, `ywing`, `awing`, `vwing`, `speeder`, `falcon`, `tie`, `t16`, `naboo` | the craft |
| `inside`, `wide` | It begins in the cockpit. The picture is as wide as the window, and otherwise 4:3 as on the console. |
| `small`, `coarse` | as on a console without its memory pak, with fewer details and a picture of half the lines, or only such a picture. All that lies over the picture is coarser then, while the picture itself stays as sharp as the window, because a pass draws into no other picture. Both words work for films and menus too. |
| `all` | Everybody is there from the beginning, even whoever a mission sends later. |
| `show` | The craft flies and fires by itself. |
| `beside 15`, `skip 1`, `high 3` | It begins near the second thing of kind 15, 3 units above it. |
| `watch 15`, `away 4` | The camera looks at such a thing from 4 units away. |

| Keyboard | Gamepad | |
|---|---|---|
| Arrows, or W, A, S, D | left stick | steers |
| Space | south | fires |
| Alt, F | east | the second weapon |
| Shift | west, right trigger | faster |
| Control | left trigger | slower |
| R | right shoulder | rolls, and turns more sharply |
| Tab, or 1 to 4 | left shoulder, the cross | the next view, or one of the four |
| C | north | how the guns fire, one after another or together |
| V | right stick | keeps the craft as it lies |
| G | left stick | what only this craft has: the wings of an X-wing, the ion cannon of a Y-wing |
| Enter | start | opens the menu of the level |

In the menus the arrows or the stick choose, Enter, Space or south takes, and Escape, Backspace or east goes back.

    puckc run $(world flyover)

needs no data: four made-up crafts fly over made-up hills. `--text "words=detail"` colours the tiles by how fine they
are, `night` has the light of lamps, and `empty` and `empty night` leave out the crafts.

The made-up flight has made-up values where the original has tables in the cartridge: the distances at which a model
gets coarser, and the sizes and colours of the effects. The levels have the real ones, as far as they need them.

A larger `y` is farther down in the world of the game. So normals of the ground with a `y` above 0 look into it, and
those of models look into the model.
