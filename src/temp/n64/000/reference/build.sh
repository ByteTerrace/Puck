#!/bin/sh
# Builds the reference: build.sh <checkout of n64-rs-decomp> <empty folder>. CC and FLAGS can name another compiler.
set -e
from=$1 to=$2 here=$(cd "$(dirname "$0")" && pwd)
mkdir -p "$to/narrow/PR"
# A matrix of the console's library is made of long numbers, which have 32 bits there.
sed 's/typedef long Mtx_t/typedef int Mtx_t/' "$from/decomp/include/ultralib/PR/mbi.h" > "$to/narrow/PR/mbi.h"
c="${CC:-gcc} -c -std=gnu99 ${FLAGS:--O2} -ffp-contract=off -fno-strict-aliasing -fwrapv -fno-pie -w -ffunction-sections
  -DPC_PORT=1 -DF5_HOST_PORT=1 -DF5_HOST_LP64=1 -D_LANGUAGE_C -include $from/pc_port/include/pc_compat_prefix.h
  -I$to/narrow -I$from/decomp/include -I$from/decomp/include/ultralib -I$from/decomp/include/ultralib/PR
  -I$from/decomp/include/ultralib/PRinternal -I$from/decomp/include/ultralib/internal -I$from/pc_port/include"
for f in math/math_lib math/euler_math math/spline_frustum world/terrain_collision world/model_collision \
  math/pose_math world/tile_lighting math/math_perspective_string fx/particles \
  gfx/dl_renderer gfx/coldtbl_tex gfx/hob_tex_downsample gfx/tex_anim gfx/rsp_othermode gfx/hob_model \
  fx/craft_thruster_fx fx/craft_shadow fx/shockwave_fx \
  libultra/gu/guMtxF2L libultra/gu/guMtxL2F libultra/gu/mtxcatl libultra/gu/mtxcatf libultra/gu/scale \
  libultra/gu/guMtxIdentF; do
  $c "$from/decomp/src/$f.c" -o "$to/$(basename $f).o"
done
# A function of this file has the name of another in a header, but is its own. Its sine is the one of the game.
$c -Dstatic= -Dinline= -Dsinf=__sinf -Dcosf=__cosf "$from/decomp/src/libultra/gu/guPerspective.c" -o "$to/guPerspective.o"
# The questions about sights have stand-ins for light and for the store of tiles, and those about light have the store itself.
$c -DTileLight_UpdateTile=Seen_UpdateTile "$from/decomp/src/world/world_load.c" -o "$to/world_load.o"
$c -DTileCache_Get=Real_TileCache_Get -DTileCache_Touch=Real_TileCache_Touch -DTileCache_Age=Real_TileCache_Age "$from/decomp/src/world/tile_cache.c" -o "$to/tile_cache.o"
# The questions about flight have stand-ins for the places on a craft, for what it can meet and for burnt ground.
$c -Dshadow_spawn_static_decal=Flying_Burn "$from/decomp/src/craft/craft_common.c" -o "$to/craft_common.o"
$c -Dhob_inst_get_hardpoint=Flying_Spot -DObj_Get=Flying_Obj "$from/decomp/src/craft/craft_collide.c" -o "$to/craft_collide.o"
# Those about the crafts themselves leave the flight out, and find the parts of a model as they are asked for.
for f in xwing ywing awing vwing falcon interceptor koelsch t16 speeder_control speeder; do
  $c -DCraft_Fly=Steering_Fly -Dhob_inst_find_node_by_name=Steering_Node -DObj_Get=Flying_Obj \
    -Dhob_inst_get_hardpoint=Shooting_Spot -DSpeeder_NotifyCableCut=Real_CableCut "$from/decomp/src/craft/$f.c" -o "$to/$f.o"
done
# A shot that is fired is only noted, but the original itself lets each kind begin and fly.
$c -DObj_Get=Flying_Obj -Dweapon_fire_projectile=Real_Fire "$from/decomp/src/weapons/weapons.c" -o "$to/weapons.o"
for f in weapons/weapons_bomb weapons/weapons_missile ai/ai_targeting; do
  $c -DObj_Get=Flying_Obj -Dhob_inst_create=Shot_Create -Dhob_inst_create_simple=Shot_Create2 -Dhob_inst_destroy=Shot_Destroy \
    -Dactor_entry_mark_dead=Real_mark_dead -Dactor_entry_clear_dead=Real_clear_dead "$from/decomp/src/$f.c" -o "$to/$(basename $f).o"
done
$c -DObj_Get=Flying_Obj -Dhob_inst_get_hardpoint=Launching_Spot -Dtex_load_single=Launch_Tex -DCraft_IsBoosting=Launch_Boosting \
  -DObj_MakeRef=Launch_MakeRef -DRef_GetId=Launch_GetId -DList_Free=Launch_Free \
  -Dhud_target_update=Real_target_update -Dhud_target_fire=Real_target_fire -Dhud_target_visibility=Real_visibility \
  "$from/decomp/src/hud/hud_target.c" -o "$to/hud_target.o"
$c -DObj_Get=Flying_Obj -DCockpit_GetHideTimer=Filming_HideTimer -DSecondary_GetAmmo=Filming_GetAmmo -DSecondary_IsType4Active=Filming_IsBomb \
  -DCamera_StartExplodeView=Real_ExplodeView -DCamera_StartDeathView=Real_DeathView -DCamera_UpdateCraft=Real_UpdateCraft -DCamera_Setup=Real_Setup \
  "$from/decomp/src/camera/camera_core.c" -o "$to/camera_core.o"
# Those who aim have others around them than the shots have, so this file is there twice, and the first shows one name.
${OBJCOPY:-objcopy} --keep-global-symbol=spatial_cone_query_entities "$to/ai_targeting.o"
$c -DObj_Get=Aiming_Obj -DObj_GetFrame=Aiming_Frame -DActor_Find=Aiming_Find -Dactor_list_iter_begin=Aiming_Begin -DList_Next=Aiming_Next \
  -Dactor_list_add=Aiming_Add -Dactor_list_remove=Aiming_Remove -Dactor_entry_mark_dead=Aim_dead -Dactor_entry_clear_dead=Aim_alive -Dspatial_cone_query_entities=Aim_cone -Dquicksort_f32_s32_pairs=Aim_sort \
  -Dspatial_raycast_entity_list=Aim_ray "$from/decomp/src/ai/ai_targeting.c" -o "$to/ai_aiming.o"
$c -DObj_Get=Aiming_Obj -DObj_GetFrame=Aiming_Frame -DActor_Find=Following_Find -Dactor_send_msg=Following_Send -DPlayer_GetObjId=Following_Player \
  -DPlayer_GetFrame=Following_PlayerFrame -DPlayer_GetFrame2=Following_PlayerFrame "$from/decomp/src/ai/ai_flight_path.c" -o "$to/ai_flight_path.o"
$c -DCockpit_HitShake=Real_HitShake "$from/decomp/src/craft/cockpit.c" -o "$to/cockpit.o"
$c -Dcraft_contrail_disable=Real_contrail_disable "$from/decomp/src/craft/contrails.c" -o "$to/contrails.o"
# The motor of the pad has names of its own there, since the flights have stand-ins for it.
$c -I"$from/decomp/src" "$here/shaking.c" -o "$to/shaking.o"
# The console has the high word of a long number first and this machine has it last, so the two words of each constant
# change places. Nothing else of a file is changed.
for f in sinf cosf; do
  sed -E 's/\{ \{ (0x[0-9a-f]{8}), (0x[0-9a-f]{8}) \} \}/{ { \2, \1 } }/' "$from/decomp/src/libultra/gu/$f.c" > "$to/$f.c"
  $c -I"$from/decomp/src/libultra/gu" "$to/$f.c" -o "$to/$f.o"
done
$c "$from/pc_port/src/hle/pc_hle_rs_asm.c" -o "$to/asm.o"
$c "$here/reference.c" -o "$to/reference.o"
# Some of the names of the original are parts of larger things.
within="g_dl_aspect_ratio=coldtbl_ptr+0x08 render_state_cmd_operand_a=coldtbl_ptr+0x20 render_state_cmd_operand_b=coldtbl_ptr+0x24
  g_coldtbl_aa_mode_cur=coldtbl_ptr+0x29 commit_generation_counter=coldtbl_ptr+0x5C g_coldtbl_tex_state_alt_flag=coldtbl_ptr+0x60
  g_dl_frame_parity=coldtbl_ptr+0x61 g_dl_mat_slot_capacity=coldtbl_ptr+0x7C g_dl_poly_batch_count=g_dl_poly_batch+4
  g_dl_patch_batch_count=g_dl_patch_batch+4 g_CtrlAxesPlayer0Y=g_CtrlAxes+4 g_PlayerCraftVars=g_Players+4
  g_GameProgressFlags=g_GameInfo+0x18"
for f in xwing ywing awing vwing speeder interceptor koelsch; do within="$within g_${f}_cockpit_gun_offsets=gun_seats"; done
for w in $within; do defs="$defs -Wl,--defsym=$w"; done
# What no question calls may stay without what it needs. Without its other files a function of the original would end here.
${CC:-gcc} -no-pie $defs -Wl,--unresolved-symbols=ignore-in-object-files -Wl,--wrap=hal_ShadePolyVertsAsm -Wl,--gc-sections "$to"/*.o -lm -lpthread -o "$to/reference"
# The main loop of the original, with stand-ins for the menus, the films and the flights.
$c -I"$from/decomp/src" "$here/looping.c" -o "$to/loop.part"
# What else it calls loads and releases things, and does nothing here.
none=; for w in Demo_RestoreSettings Demo_UseHighRes Font_InitAll Rand_Seed __osMotorAccess drive_mount_cells_store drive_mount_load \
  drive_mount_release level_config_apply_display level_load_core_dispatch level_load_init level_unload_cleanup overlay_load_by_id \
  prof_set_enabled save_system_init; do none="$none -Wl,--defsym=$w=looping_none"; done
${CC:-gcc} -no-pie $none "$to/loop.part" -o "$to/looping"
