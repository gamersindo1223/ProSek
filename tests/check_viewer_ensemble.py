"""Verify only the two synthetic files from ProSek.Viewer.EnsembleChecks.ExportSamples.

blender --background --factory-startup --python-exit-code 1 --python tests/check_viewer_ensemble.py -- -ensemble-check-dir DIR

Use Blender 5.1's bundled FBX add-on (import_scene.fbx) for explicit zero frame
shift and original subframe keys. No scene, preferences or other files are saved.
"""

import math
import sys
from itertools import permutations
from pathlib import Path

import bpy
from bpy_extras.anim_utils import action_get_channelbag_for_slot
from mathutils import Vector


FPS = 24
FRAMES = (0, 1, 2, 3, 3.75)  # 0.15625 s, not rounded up to a full fourth frame
TOL = 2e-4


def check(condition, message):
    if not condition:
        raise AssertionError(message)


def near(actual, expected, label):
    check(math.dist(actual, expected) <= TOL, f"{label}: {tuple(actual)} != {expected}")


def check_track(owner, path):
    # Blender 5.1 stores curves per slot. An unbound action in bpy.data isn't playback.
    anim = owner.animation_data
    bag = action_get_channelbag_for_slot(anim.action, anim.action_slot) if anim else None
    curves = [c for c in bag.fcurves if c.data_path == path] if bag else []
    label = f"{owner.name}: {path}"
    check(curves, f"No assigned curves for {label}")
    for curve in curves:
        frames = tuple(k.co[0] for k in curve.keyframe_points)
        check(len(frames) == len(FRAMES), f"{label}: keys at {frames}, expected {FRAMES}")
        near(frames, FRAMES, f"{label}[{curve.array_index}] key times")


def check_skin(mesh):
    keys = mesh.data.shape_keys
    check(keys and len(keys.key_blocks) == 3 and 'Lift' in keys.key_blocks and 'Side' in keys.key_blocks,
          f"{mesh.name}: expected basis, Lift and Side")
    check_track(keys, keys.key_blocks['Lift'].path_from_id('value'))
    rigs = [m.object for m in mesh.modifiers if m.type == 'ARMATURE' and m.show_viewport]
    check(len(rigs) == 1 and rigs[0] and rigs[0].type == 'ARMATURE', f"{mesh.name}: bad armature binding")
    rig = rigs[0]
    check(len(rig.pose.bones) == 1 and 'Joint' in rig.pose.bones and rig.data.bones['Joint'].use_deform,
          f"{rig.name}: expected a single deforming Joint")
    group = mesh.vertex_groups.get('Joint')
    check(group is not None, f"{mesh.name}: missing Joint weights")
    near(tuple(group.weight(v.index) for v in mesh.data.vertices), (1, 1, 1), f"{mesh.name} skin weights")
    return rig


def check_triangle(obj, graph, expected, label):
    # Test skinning *after* the shape keys and armature modifier. Importers may
    # reorder vertices, and two vertices coincide at full Lift: preserve multiplicity.
    evaluated = obj.evaluated_get(graph)
    points = [tuple(evaluated.matrix_world @ v.co) for v in evaluated.data.vertices]
    check(len(points) == 3 and any(all(math.dist(a, b) <= TOL for a, b in zip(order, expected))
                                   for order in permutations(points)),
          f"{label} {obj.name}: world vertices {points}, expected {expected}")


def verify(path):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.render.fps, scene.render.fps_base = FPS, 1.0
    scene.frame_start = 0
    if path.suffix == '.glb':
        result = bpy.ops.import_scene.gltf(filepath=str(path), disable_bone_shape=True)
    else:
        result = bpy.ops.import_scene.fbx(filepath=str(path), use_anim=True, anim_offset=0.0, use_image_search=False)
    check(result == {'FINISHED'}, f"{path.name}: import returned {result}")
    near((scene.render.fps / scene.render.fps_base,), (FPS,), 'scene fps')
    objects = [obj for obj in scene.objects if obj.type == 'MESH']
    meshes = {obj.data.name: obj for obj in objects}
    check(len(objects) == 3 and set(meshes) == {'Stage', 'Left', 'Right'},
          f"Expected three named meshes; got {[(obj.name, obj.data.name) for obj in objects]}")
    for obj in objects:
        check(len(obj.data.vertices) == 3 and len(obj.data.polygons) == 1 and
              len(obj.data.polygons[0].vertices) == 3, f"{obj.name}: expected one triangle")
    stage, left, right = (meshes[name] for name in ('Stage', 'Left', 'Right'))
    # The source mesh is shared: Stage retains the targets but must inherit neither actor's animation.
    stage_keys = stage.data.shape_keys
    check(stage.parent and stage_keys and not any(m.type == 'ARMATURE' for m in stage.modifiers) and
          not (stage_keys.animation_data and stage_keys.animation_data.action), 'Stage must remain rigid')
    near(tuple(stage_keys.key_blocks[name].value for name in ('Lift', 'Side')), (0, 0), 'stage morph defaults')
    a, b = check_skin(left), check_skin(right)
    check(a != b and b.parent and {a, b} == {obj for obj in scene.objects if obj.type == 'ARMATURE'},
          'Expected separate armatures for both actors, with the second under its scale node')
    check_track(stage.parent, 'location')
    check_track(a, 'location')
    check_track(b.parent, 'scale')
    joint = a.pose.bones['Joint']
    rotation = 'rotation_quaternion' if joint.rotation_mode == 'QUATERNION' else 'rotation_euler'
    check_track(a, joint.path_from_id(rotation))

    for frame in FRAMES:
        scene.frame_set(int(frame), subframe=frame % 1)
        graph = bpy.context.evaluated_depsgraph_get()
        label = f"{path.name} frame {frame}"
        f = frame / FRAMES[-1]
        # Unity -> file: reflect X. Y-up file -> Blender: (x, -z, y).
        near(stage.parent.matrix_world.translation, (-11 - f, 0, 0), label + ' stage translation')
        near(a.matrix_world.translation, (-10, 0, 2 + f), label + ' left translation')
        near(b.matrix_world.to_scale(), (1 + f,) * 3, label + ' right scale')
        for obj, lift in ((left, f), (right, 1 - f)):
            blocks = obj.data.shape_keys.key_blocks
            near((blocks['Lift'].value, blocks['Side'].value), (lift, .25), label + ' ' + obj.name + ' weights')

        angle = math.radians(40 * f)
        c, s = math.cos(angle), math.sin(angle)
        # Compare the pose relative to rest in world axes, independent of bone-roll conventions.
        basis = a.matrix_world.to_3x3()
        delta = joint.matrix.to_3x3() @ joint.bone.matrix_local.to_3x3().inverted()
        near(basis @ delta @ basis.inverted() @ Vector((1, 0, 0)), (c, 0, -s), label + ' joint rotation')
        check_triangle(stage, graph, [(-11 - f, 0, 0), (-12 - f, 0, 0), (-11 - f, 0, 1)], label)
        check_triangle(left, graph, [(-10 - c * x + s * y, 0, 2 + f + s * x + c * y)
                                     for x, y in ((0, f), (1.25, 0), (0, 1))], label)
        check_triangle(right, graph, [(-10 - (1 + f) * x, 0, (1 + f) * y)
                                      for x, y in ((0, 1 - f), (1.25, 0), (0, 1))], label)
    print(f"PASS {path.name}: {len(FRAMES)} samples at {FPS} fps, rigid stage, two skinned triangles, Lift/Side")


def main():
    check(bpy.app.background and '--factory-startup' in sys.argv, 'Require --background --factory-startup')
    args = sys.argv[sys.argv.index('--') + 1:] if '--' in sys.argv else []
    check(len(args) == 2 and args[0] == '-ensemble-check-dir', 'Expected -- -ensemble-check-dir DIR')
    folder = Path(args[1]).absolute()
    check(not folder.drive.startswith('\\\\') and folder.is_dir(), 'Expected an existing local directory')
    samples = [folder / ('ensemble-check.' + ext) for ext in ('glb', 'fbx')]
    for path in samples:
        check(path.is_file() and path.stat().st_size > 0, f"Missing synthetic sample: {path}")
    print(f"Checking synthetic ensemble with Blender {bpy.app.version_string}")
    for path in samples:
        print(f"Importing {path.name}", flush=True)
        verify(path)


if __name__ == '__main__':
    main()
