# Reads a RenderDoc capture inside RenderDoc's own qrenderdoc.exe, which holds RenderDoc's Python module, and writes
# what it found as text. tools/Scripts/ReadCapture.ps1 runs it: qrenderdoc.exe --ui-python RenderDoc.py, with the
# request in the JSON file that the environment variable MAGIC_RENDERDOC_REQUEST names:
#   {"capture": <.rdc>, "out": <text file>, "ask": "actions" | "textures" | "pixel" | "event",
#    "x": <pixel>, "y": <pixel>, "event": <event id>, "texture": <a texture's name, or a part of it>}
# - actions: each action of the frame, with its event id, its name and the targets it writes.
# - textures: each texture, with its id, its name and its size.
# - pixel: the history of one pixel of a texture: each event that wrote it, the value before and after, and whether
#   a test rejected it. The texture is the one of the name "texture", else the target of the last action.
# - event: what one event reads and writes: its name, its targets and each resource that its shaders reach.
# An answer goes to "out". When the read fails, the reason goes to "out" with .failed after it, and "out" is not
# written. It ends the process itself, so the window that qrenderdoc opens closes. No run of it needs a scene of
# Blender.
import json
import os
import traceback

import renderdoc as rd

# The uses of a texture by an event that write it. A use that this version of RenderDoc does not have is left out.
WRITES = {getattr(rd.ResourceUsage, name) for name in (
    'ColorTarget', 'DepthStencilTarget', 'Clear', 'GenMips', 'Resolve', 'ResolveDst', 'Copy', 'CopyDst',
    'VS_RWResource', 'HS_RWResource', 'DS_RWResource', 'GS_RWResource', 'PS_RWResource', 'CS_RWResource',
    'TS_RWResource', 'MS_RWResource', 'All_RWResource') if hasattr(rd.ResourceUsage, name)}


def walk(actions, depth=0):
    for action in actions:
        yield action, depth
        yield from walk(action.children, depth + 1)


def name_of(controller, resource):
    for each in controller.GetResources():
        if each.resourceId == resource:
            return each.name
    return str(resource)


def actions(controller, out):
    for action, depth in walk(controller.GetRootActions()):
        targets = [name_of(controller, o) for o in action.outputs if o != rd.ResourceId.Null()]
        written = f'  -> {", ".join(targets)}' if targets else ''
        out.write(f'{action.eventId:6} {"  " * depth}{action.GetName(controller.GetStructuredFile())}{written}\n')


def textures(controller, out):
    names = {r.resourceId: r.name for r in controller.GetResources()}
    for texture in controller.GetTextures():
        out.write(f'{str(texture.resourceId):>14} {texture.width}x{texture.height} {texture.format.Name():<24} '
                  f'{names.get(texture.resourceId, "")}\n')


def find_texture(controller, part):
    """
    The texture of the name part, else the target of the last action that has one, and a line that says which
    texture it took when more than one has the name. A whole name comes before a part of a name, and case does not
    count.
    """
    if not part:
        last = rd.ResourceId.Null()
        for action, _ in walk(controller.GetRootActions()):
            for output in action.outputs:
                if output != rd.ResourceId.Null():
                    last = output
        return last, ''
    kinds = (rd.ResourceType.Texture, rd.ResourceType.SwapchainImage)
    textures_ = [each for each in controller.GetResources() if each.type in kinds]
    found = [each for each in textures_ if each.name.lower() == part.lower()]
    if not found:
        found = [each for each in textures_ if part.lower() in each.name.lower()]
        names = sorted({each.name for each in found})
        if not names:
            raise SystemExit(f'No texture has {part!r} in its name: ask "textures" for the list.')
        if len(names) > 1:
            raise SystemExit(f'More than one name of a texture holds {part!r}. Give the whole name of one of these: '
                             f'{", ".join(names)}.')
    if len(found) == 1:
        return found[0].resourceId, ''
    # A texture that lives only in a frame has one image for each frame in flight, each under the same name. The
    # frame of the capture writes one of them, and its events tell which.
    writes = [sum(1 for use in controller.GetUsage(each.resourceId) if use.usage in WRITES) for each in found]
    taken = writes.index(max(writes))
    others = ', '.join(f'{found[i].resourceId} with {writes[i]}' for i in range(len(found)) if i != taken)
    said = (f'{len(found)} textures have the name {found[taken].name}. This is {found[taken].resourceId}, which '
            f'{writes[taken]} event(s) of the frame write. Not read: {others}.\n')
    if max(writes) == 0:
        said += 'No event of the frame writes one of them, so the history can be of another frame.\n'
    return found[taken].resourceId, said


def pixel(controller, out, request):
    texture, said = find_texture(controller, request.get('texture'))
    out.write(said)
    event = request.get('event') or max(a.eventId for a, _ in walk(controller.GetRootActions()))
    controller.SetFrameEvent(event, True)
    x, y = int(request['x']), int(request['y'])
    sub = rd.Subresource(0, 0, 0)
    history = controller.PixelHistory(texture, x, y, sub, rd.CompType.Typeless)
    out.write(f'pixel {x} {y} of {name_of(controller, texture)}, up to event {event}: {len(history)} change(s)\n')
    structured = controller.GetStructuredFile()
    names = {a.eventId: a.GetName(structured) for a, _ in walk(controller.GetRootActions())}
    described = next((t for t in controller.GetTextures() if t.resourceId == texture), None)
    # A texture of whole numbers, such as the visibility buffer's ids, prints them as numbers, not as floats.
    whole = described is not None and described.format.compType in (rd.CompType.UInt, rd.CompType.SInt)
    # A depth texture holds no colour: its value is the depth.
    deep = described is not None and described.format.compType == rd.CompType.Depth
    for mod in history:
        name = names.get(mod.eventId, '')
        if deep:
            before, after = [mod.preMod.depth], [mod.postMod.depth]
        else:
            before = mod.preMod.col.uintValue if whole else mod.preMod.col.floatValue
            after = mod.postMod.col.uintValue if whole else mod.postMod.col.floatValue
        rejected = [flag for flag in ('sampleMasked', 'backfaceCulled', 'depthClipped', 'scissorClipped',
                                      'shaderDiscarded', 'depthTestFailed', 'stencilTestFailed')
                    if getattr(mod, flag, False)]
        shown = '{}' if whole else '{:.5g}'
        out.write(f'{mod.eventId:6} {name}\n'
                  f'       before {" ".join(shown.format(v) for v in before[:4])}'
                  f'   after {" ".join(shown.format(v) for v in after[:4])}'
                  f'{"   rejected: " + ", ".join(rejected) if rejected else ""}\n')


def event(controller, out, request):
    eid = int(request['event'])
    controller.SetFrameEvent(eid, True)
    structured = controller.GetStructuredFile()
    action = next((a for a, _ in walk(controller.GetRootActions()) if a.eventId == eid), None)
    out.write(f'event {eid}: {action.GetName(structured) if action else "no action"}\n')
    if action:
        for output in action.outputs:
            if output != rd.ResourceId.Null():
                out.write(f'  writes the target {name_of(controller, output)}\n')
    for access in controller.GetDescriptorAccess():
        stage = str(access.stage).split('.')[-1]
        kind = str(access.type).split('.')[-1]
        # A descriptor that RenderDoc cannot resolve says so with RenderDoc's error, and is never shown as unbound.
        try:
            described = controller.GetDescriptors(access.descriptorStore, [rd.DescriptorRange(access)])
        except (RuntimeError, TypeError, ValueError) as failure:
            out.write(f'  {stage} {kind} slot {access.index}: not read ({failure})\n')
            continue
        resource = described[0].resource if described else rd.ResourceId.Null()
        held = name_of(controller, resource) if resource != rd.ResourceId.Null() else 'nothing bound'
        out.write(f'  {stage} {kind} slot {access.index}: {held}\n')


def main():
    with open(os.environ['MAGIC_RENDERDOC_REQUEST'], encoding='utf-8') as f:
        request = json.load(f)
    # The answer goes to a file of its own name first and takes the name that the request gives only at the end, so a
    # replay that crashes RenderDoc leaves no answer behind, and tools/Scripts/ReadCapture.ps1 tries again.
    written = request['out'] + '.part'
    failed = False
    with open(written, 'w', encoding='utf-8') as out:
        try:
            capture = rd.OpenCaptureFile()
            result = capture.OpenFile(request['capture'], '', None)
            if result != rd.ResultCode.Succeeded:
                raise SystemExit(f'RenderDoc cannot open {request["capture"]}: {result}')
            result, controller = capture.OpenCapture(rd.ReplayOptions(), None)
            if result != rd.ResultCode.Succeeded:
                raise SystemExit(f'RenderDoc cannot replay {request["capture"]}: {result}')
            ask = request['ask']
            {'actions': lambda: actions(controller, out), 'textures': lambda: textures(controller, out),
             'pixel': lambda: pixel(controller, out, request), 'event': lambda: event(controller, out, request)}[ask]()
            controller.Shutdown()
            capture.Shutdown()
        except SystemExit as stop:
            failed = True
            out.write(f'{stop}\n')
        except BaseException:
            failed = True
            out.write(traceback.format_exc())
    os.replace(written, request['out'] + ('.failed' if failed else ''))


main()
# qrenderdoc opens its window before it runs a script, and only the end of the process closes it again.
os._exit(0)
