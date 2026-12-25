using System.Runtime.InteropServices;
using System.Text;
using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Media;
using Magic.VulkanGraphics.Device;
using Magic.VulkanGraphics.Heap;
using Magic.VulkanGraphics.Pipelines;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics.Frames;

/// <summary>
/// Turns a frame's <see cref="GpuCommands"/> into Vulkan commands, with the barriers each pass needs.
/// </summary>
/// <remarks>
/// It puts the barriers of each batch's uses as one call before the batch, a debug group and timestamps around each
/// pass, its draws inside dynamic rendering, and each command as the call it names. It keeps what each buffer and
/// texture level was last used as, so a barrier knows what it moves from.
/// </remarks>
internal sealed unsafe class VulkanRecorder(
    VulkanDevice device,
    VulkanResources resources,
    VulkanHeap heap,
    VulkanShaders shaders
)
{
    private const int MaxTargets = 8;

    private readonly List<VkBufferMemoryBarrier2> _bufferBarriers = [];

    private readonly List<VkImageMemoryBarrier2> _imageBarriers = [];

    // The buffers that got a barrier for the pass in work, each with what it was before the pass.
    private readonly List<(VulkanBuffer Buffer, GpuAccess Access, GpuAccess LastWrite)> _passBuffers = [];

    // The storage of what Prepare returns, kept so that no frame allocates it.
    private readonly List<(VulkanPipeline? Pipeline, (uint X, uint Y, uint Z) GroupSize)> _bound = [];

    private readonly List<Recording> _recordings = [];

    // The names of the passes that logged a fault. A fault holds for many frames, so a pass logs only its first.
    private readonly HashSet<string> _faultyPasses = [];

    /// <summary>
    /// Finds how each pass of the frame is recorded, with the pipeline and group size of each in
    /// <paramref name="bound"/>, both by the index of the pass and valid until the next call.
    /// </summary>
    /// <remarks>
    /// A pass whose shaders are not built yet is left out, and what it writes keeps what it held. A draw pass of those
    /// still clears the targets that it loads with <see cref="TargetLoad.Clear"/>, as a later pass can keep what the
    /// clear wrote. The caller can leave a pass out of the recordings, such as a pass that uses a texture with no
    /// memory, before <see cref="Record"/>.
    /// </remarks>
    public Span<Recording> Prepare(
        in GpuCommands commands,
        out ReadOnlySpan<(VulkanPipeline? Pipeline, (uint X, uint Y, uint Z) GroupSize)> bound
    )
    {
        _bound.Clear();
        _recordings.Clear();
        foreach (GpuPass pass in commands.Passes.Span)
        {
            VulkanShader? shader = GetShader(pass);
            VulkanPipeline? pipeline = GetPipeline(pass, shader);
            _recordings.Add(GetRecording(pass, pipeline));
            _bound.Add((pipeline, shader?.GroupSize ?? (1, 1, 1)));
        }

        bound = CollectionsMarshal.AsSpan(_bound);

        return CollectionsMarshal.AsSpan(_recordings);
    }

    /// <summary>
    /// How <see cref="Prepare"/> records <paramref name="pass"/>, before the frame's image table is made.
    /// </summary>
    /// <remarks>
    /// It starts the builds that the pass needs.
    /// </remarks>
    public Recording GetRecording(in GpuPass pass) => GetRecording(pass, GetPipeline(pass, GetShader(pass)));

    /// <summary>
    /// Records the frame's passes as <see cref="Prepare"/> gave them, batch by batch, and gives how many barrier calls
    /// it put in.
    /// </summary>
    /// <remarks>
    /// A draw pass whose targets cannot be drawn into is left out in <paramref name="recordings"/>.
    /// </remarks>
    public int Record(
        VulkanFrame frame,
        in GpuCommands commands,
        Span<Recording> recordings,
        ReadOnlySpan<(VulkanPipeline? Pipeline, (uint X, uint Y, uint Z) GroupSize)> bound
    )
    {
        VkCommandBuffer cmd = frame.CommandBuffer;
        VkDeviceApi api = device.Api;
        api.vkCmdBindDescriptorSets(cmd, VkPipelineBindPoint.Compute, heap.PipelineLayout, 0, heap.Set);
        api.vkCmdBindDescriptorSets(cmd, VkPipelineBindPoint.Graphics, heap.PipelineLayout, 0, heap.Set);
        int barrierCalls = 0;
        for (int batchIndex = 0; batchIndex < commands.BatchStarts.Length; batchIndex++)
        {
            ReadOnlySpan<GpuPass> batch = commands.GetBatch(batchIndex);
            int first = commands.BatchStarts.Span[batchIndex];

            _bufferBarriers.Clear();
            _imageBarriers.Clear();
            AddBarriers(batch, recordings.Slice(first, batch.Length));
            if (Flush(cmd))
                barrierCalls++;

            RecordBatch(frame, batch, recordings.Slice(first, batch.Length), bound.Slice(first, batch.Length), first);
        }

        return barrierCalls;
    }

    /// <summary>
    /// Moves every level of a texture to <paramref name="access"/>.
    /// </summary>
    public void TransitionTo(VkCommandBuffer cmd, VulkanTexture texture, GpuAccess access)
    {
        _bufferBarriers.Clear();
        _imageBarriers.Clear();
        AddImageBarrier(texture, -1, access);
        Flush(cmd);
    }

    /// <summary>
    /// Makes each command after it wait for all the work before it, the frames before included.
    /// </summary>
    public void WaitForAll(VkCommandBuffer cmd)
    {
        VkMemoryBarrier2 barrier = new()
        {
            srcStageMask = VkPipelineStageFlags2.AllCommands,
            srcAccessMask = VkAccessFlags2.MemoryWrite,
            dstStageMask = VkPipelineStageFlags2.AllCommands,
            dstAccessMask = VkAccessFlags2.MemoryRead | VkAccessFlags2.MemoryWrite,
        };
        VkDependencyInfo dependency = new() { memoryBarrierCount = 1, pMemoryBarriers = &barrier };
        device.Api.vkCmdPipelineBarrier2(cmd, &dependency);
    }

    /// <summary>
    /// Copies the first <paramref name="bytes"/> of <paramref name="from"/> into <paramref name="to"/>, after the work
    /// that used <paramref name="from"/> before is done with it.
    /// </summary>
    public void CopyBuffer(VkCommandBuffer cmd, VulkanBuffer from, VulkanBuffer to, ulong bytes)
    {
        _bufferBarriers.Clear();
        _imageBarriers.Clear();
        _passBuffers.Clear();
        AddBufferBarrier(from, GpuAccess.CopySource);
        AddBufferBarrier(to, GpuAccess.CopyDestination);
        Flush(cmd);
        VkBufferCopy region = new() { size = bytes };
        device.Api.vkCmdCopyBuffer(cmd, from.Buffer, to.Buffer, 1, &region);
    }

    private static Recording GetRecording(in GpuPass pass, VulkanPipeline? pipeline)
    {
        if (pass.Kind == GpuPassKind.Transfer || pipeline is not null)
            return Recording.Recorded;

        return pass.Kind == GpuPassKind.Draw && IsClearing(pass.Targets) ? Recording.ClearsOnly : Recording.LeftOut;
    }

    // A discard writes nothing, so it does not count as a clear.
    private static bool IsClearing(in GpuRenderTargets targets)
    {
        for (int i = 0; i < targets.ColorCount; i++)
        {
            if (targets.GetColorTarget(i).Load == TargetLoad.Clear)
                return true;
        }

        return targets.Depth is { Load: TargetLoad.Clear };
    }

    private static bool IsSameRead(GpuAccess before, GpuAccess access) => before == access && access.IsSharedRead();

    private static VkImageSubresourceLayers GetLayers(VulkanTexture texture, uint level) =>
        new(texture.Description.Format.ToAspect(), level, 0, 1);

    private static VkExtent3D GetExtent(VulkanTexture texture, uint level) =>
        new(
            Math.Max(1u, (uint)texture.Description.Width >> (int)level),
            Math.Max(1u, (uint)texture.Description.Height >> (int)level),
            Math.Max(1u, (uint)texture.Description.Depth >> (int)level)
        );

    private VulkanShader? GetShader(in GpuPass pass) => pass.Shader is { } entry ? shaders.Get(entry) : null;

    private VulkanPipeline? GetPipeline(in GpuPass pass, VulkanShader? shader) =>
        pass.DrawShaders is { } drawn ? shaders.Get(drawn, pass.Targets) : shader?.Pipeline;

    // Records the passes of a batch whose barriers are in. first is the index of its first pass in the frame. A draw pass
    // that cannot begin its rendering is left out in recordings.
    private void RecordBatch(
        VulkanFrame frame,
        ReadOnlySpan<GpuPass> batch,
        Span<Recording> recordings,
        ReadOnlySpan<(VulkanPipeline? Pipeline, (uint X, uint Y, uint Z) GroupSize)> bound,
        int first
    )
    {
        for (int i = 0; i < batch.Length; i++)
        {
            (VulkanPipeline? pipeline, (uint X, uint Y, uint Z) groupSize) = bound[i];
            if (recordings[i] == Recording.ClearsOnly)
                RecordClears(frame.CommandBuffer, batch[i]);
            else if (
                recordings[i] == Recording.Recorded
                && !TryRecordPass(frame, batch[i], pipeline, groupSize, first + i)
            )
            {
                recordings[i] = Recording.LeftOut;
            }
        }
    }

    // Records a pass whose barriers are in, inside a debug group with a timestamp at each end. False for a draw pass
    // that cannot begin its rendering: it runs none of its commands, as a draw outside a render pass is not valid.
    private bool TryRecordPass(
        VulkanFrame frame,
        in GpuPass pass,
        VulkanPipeline? pipeline,
        (uint X, uint Y, uint Z) groupSize,
        int passIndex
    )
    {
        VkCommandBuffer cmd = frame.CommandBuffer;
        VkDeviceApi api = device.Api;
        BeginGroup(cmd, pass.Name);
        frame.Timestamps.Write(cmd, pass.Name, passIndex);
        bool isDrawing = pass.Kind == GpuPassKind.Draw;
        bool isBegun = !isDrawing || TryBeginRendering(cmd, pass);
        if (isBegun)
        {
            if (pipeline is not null)
                api.vkCmdBindPipeline(cmd, pipeline.BindPoint, pipeline.Pipeline);

            foreach (GpuCommand command in pass.Commands.Span)
            {
                Run(cmd, pass.Name, command, groupSize);
            }

            if (isDrawing)
                api.vkCmdEndRendering(cmd);
        }

        frame.Timestamps.Write(cmd, pass.Name, passIndex);
        EndGroup(cmd);

        return isBegun;
    }

    // For a draw pass whose shaders are not built yet: it begins and ends its rendering, so its targets clear.
    private void RecordClears(VkCommandBuffer cmd, in GpuPass pass)
    {
        BeginGroup(cmd, pass.Name, " (clear only)"u8);
        if (TryBeginRendering(cmd, pass))
            device.Api.vkCmdEndRendering(cmd);

        EndGroup(cmd);
    }

    // The group's label is the name, then the suffix.
    private void BeginGroup(VkCommandBuffer cmd, string name, ReadOnlySpan<byte> suffix = default)
    {
        if (!device.HasDebugUtils)
            return;

        int bytes = Encoding.UTF8.GetByteCount(name);
        byte* label = stackalloc byte[bytes + suffix.Length + 1];
        Encoding.UTF8.GetBytes(name, new Span<byte>(label, bytes));
        suffix.CopyTo(new Span<byte>(label + bytes, suffix.Length));
        label[bytes + suffix.Length] = 0;
        VkDebugUtilsLabelEXT info = new() { pLabelName = label };
        device.InstanceApi.vkCmdBeginDebugUtilsLabelEXT(cmd, &info);
    }

    private void EndGroup(VkCommandBuffer cmd)
    {
        if (device.HasDebugUtils)
            device.InstanceApi.vkCmdEndDebugUtilsLabelEXT(cmd);
    }

    // Whether the pass logs this fault: only its first fault in the run.
    private bool IsFirstFault(string pass) => _faultyPasses.Add(pass);

    // A command of the pass is lost, as a resource that it names has left the heap.
    private void LogMissing(string pass, in GpuCommand command)
    {
        if (IsFirstFault(pass))
            ProcessLog.One.Error(
                $"The pass {pass} loses a {command.Kind}: resource {command.Id} or {command.Id2} left the heap."
            );
    }

    // Adds the barriers that the passes of a batch need, as recordings records each.
    private void AddBarriers(ReadOnlySpan<GpuPass> batch, ReadOnlySpan<Recording> recordings)
    {
        for (int i = 0; i < batch.Length; i++)
        {
            if (recordings[i] == Recording.Recorded)
                AddBarriers(batch[i].Name, batch[i].Uses.Span);
            else if (recordings[i] == Recording.ClearsOnly)
                AddTargetBarriers(batch[i].Name, batch[i].Uses.Span);
        }
    }

    private void AddBarriers(string pass, ReadOnlySpan<GpuUse> uses)
    {
        _passBuffers.Clear();
        foreach (GpuUse use in uses)
        {
            if (use.IsTexture)
                AddTextureBarrier(pass, use);
            else if (resources.Buffers[use.Id] is { } buffer)
                AddBufferBarrier(buffer, use.Access);
            else if (IsFirstFault(pass))
                ProcessLog.One.Warn($"The pass {pass} uses buffer {use.Id}, which is gone.");
        }
    }

    private void AddTextureBarrier(string pass, in GpuUse use)
    {
        if (resources.Textures[use.Id] is { } texture)
            AddImageBarrier(texture, use.Level, use.Access);
        else if (IsFirstFault(pass))
            ProcessLog.One.Warn($"The pass {pass} uses texture {use.Id}, which is gone.");
    }

    // For a pass that records only its clears.
    private void AddTargetBarriers(string pass, ReadOnlySpan<GpuUse> uses)
    {
        foreach (GpuUse use in uses)
        {
            if (use.Access is GpuAccess.ColorTarget or GpuAccess.DepthTarget)
                AddBarriers(pass, [use]);
        }
    }

    private void AddBufferBarrier(VulkanBuffer buffer, GpuAccess access)
    {
        GpuAccess before = buffer.Access;
        if (IsSameRead(before, access))
            return;

        // A pass can use a buffer in more than one way, such as a dispatch that reads its arguments from a buffer
        // that its shader writes. Each of these uses moves from what the buffer was before the pass, because barriers
        // in one call do not chain. After the pass, the buffer is as its write left it.
        GpuAccess lastWrite = buffer.LastWrite;
        bool isFirstUse = true;
        foreach ((VulkanBuffer used, GpuAccess usedAs, GpuAccess written) in CollectionsMarshal.AsSpan(_passBuffers))
        {
            if (used != buffer)
                continue;

            (before, lastWrite, isFirstUse) = (usedAs, written, false);

            break;
        }

        if (isFirstUse)
            _passBuffers.Add((buffer, before, lastWrite));

        if (isFirstUse || !access.IsSharedRead() || buffer.Access.IsSharedRead())
            buffer.Access = access;

        if (access.IsWrite())
            buffer.LastWrite = access;

        if (IsSameRead(before, access))
            return;

        // A read of another kind after a read waits for the last write: the barriers of one batch go in one call, and
        // barriers in one call do not chain, so a barrier from the first read would not carry that write.
        if (before.IsSharedRead() && access.IsSharedRead())
            before = lastWrite;

        (VkPipelineStageFlags2 beforeStages, VkAccessFlags2 beforeAccess) = before.ToStageAndAccess();
        (VkPipelineStageFlags2 afterStages, VkAccessFlags2 afterAccess) = access.ToStageAndAccess();
        _bufferBarriers.Add(
            new VkBufferMemoryBarrier2(buffer.Buffer, beforeStages, beforeAccess, afterStages, afterAccess)
        );
    }

    // One barrier for each run of levels last used alike. A read after the same read needs none.
    private void AddImageBarrier(VulkanTexture texture, int level, GpuAccess access)
    {
        bool isDepth = texture.Description.Format.IsDepth;
        VkImageLayout newLayout = access.ToLayout(isDepth);
        (VkPipelineStageFlags2 afterStages, VkAccessFlags2 afterAccess) = access.ToStageAndAccess();
        GpuAccess[] accesses = texture.Accesses;
        int first = level < 0 ? 0 : level;
        int last = level < 0 ? accesses.Length - 1 : level;
        int runStart = first;
        for (int i = first; i <= last; i++)
        {
            bool isRunEnd = i == last || accesses[i + 1] != accesses[runStart];
            if (!isRunEnd)
                continue;

            GpuAccess before = accesses[runStart];
            if (!IsSameRead(before, access))
            {
                // A first use waits for the transient textures that held the same memory before it.
                (VkPipelineStageFlags2 beforeStages, VkAccessFlags2 beforeAccess) =
                    before == GpuAccess.None ? texture.AliasWait : before.ToStageAndAccess();
                VkImageSubresourceRange range = new(
                    texture.Description.Format.ToAspect(),
                    (uint)runStart,
                    (uint)(i - runStart + 1),
                    0,
                    1
                );
                _imageBarriers.Add(
                    new VkImageMemoryBarrier2(
                        texture.Image,
                        range,
                        beforeStages,
                        beforeAccess,
                        afterStages,
                        afterAccess,
                        before.ToLayout(isDepth),
                        newLayout
                    )
                );
            }

            Array.Fill(accesses, access, runStart, i - runStart + 1);
            runStart = i + 1;
        }
    }

    // Puts in the barriers added, as one call. False when there are none.
    private bool Flush(VkCommandBuffer cmd)
    {
        if (_bufferBarriers.Count == 0 && _imageBarriers.Count == 0)
            return false;

        Span<VkBufferMemoryBarrier2> buffers = CollectionsMarshal.AsSpan(_bufferBarriers);
        Span<VkImageMemoryBarrier2> images = CollectionsMarshal.AsSpan(_imageBarriers);
        fixed (VkBufferMemoryBarrier2* buffersPointer = buffers)
        fixed (VkImageMemoryBarrier2* imagesPointer = images)
        {
            VkDependencyInfo dependency = new()
            {
                bufferMemoryBarrierCount = (uint)buffers.Length,
                pBufferMemoryBarriers = buffersPointer,
                imageMemoryBarrierCount = (uint)images.Length,
                pImageMemoryBarriers = imagesPointer,
            };
            device.Api.vkCmdPipelineBarrier2(cmd, &dependency);
        }

        return true;
    }

    // False when a target is gone or the targets cannot be drawn into: the caller then runs none of the pass's
    // commands.
    private bool TryBeginRendering(VkCommandBuffer cmd, in GpuPass pass)
    {
        GpuRenderTargets targets = pass.Targets;
        if (targets.ColorCount > MaxTargets)
        {
            if (IsFirstFault(pass.Name))
                ProcessLog.One.Error(
                    $"The pass {pass.Name} draws into {targets.ColorCount} targets: at most {MaxTargets} can be."
                );

            return false;
        }

        VkRenderingAttachmentInfo* colors = stackalloc VkRenderingAttachmentInfo[MaxTargets];
        uint width = 0;
        uint height = 0;
        string name = pass.Name;
        for (int i = 0; i < targets.ColorCount; i++)
        {
            if (!TryAttach(targets.GetColorTarget(i), VkImageLayout.ColorAttachmentOptimal, out colors[i]))
                return false;
        }

        VkRenderingAttachmentInfo depth = new();
        if (
            targets.Depth is { } depthTarget
            && !TryAttach(depthTarget, VkImageLayout.DepthAttachmentOptimal, out depth)
        )
        {
            return false;
        }

        if (width == 0 || height == 0)
        {
            if (IsFirstFault(pass.Name))
                ProcessLog.One.Error($"The pass {pass.Name} draws into nothing.");

            return false;
        }

        VkRenderingInfo rendering = new()
        {
            renderArea = new VkRect2D(0, 0, width, height),
            layerCount = 1,
            colorAttachmentCount = (uint)targets.ColorCount,
            pColorAttachments = colors,
            pDepthAttachment = targets.Depth is null ? null : &depth,
        };
        device.Api.vkCmdBeginRendering(cmd, &rendering);
        // Vulkan's viewport grows down, so it is flipped to +Y up. Clockwise triangles stay clockwise.
        device.Api.vkCmdSetViewport(cmd, 0, height, width, -(float)height, 0, 1);
        device.Api.vkCmdSetScissor(cmd, 0, 0, width, height);

        return true;

        // The attachment over level 0 of a target, cleared to zero if it clears; the pass is the level's size.
        bool TryAttach(in GpuTarget target, VkImageLayout layout, out VkRenderingAttachmentInfo attachment)
        {
            attachment = default;
            if (resources.Textures[target.Texture.Id] is not { } texture || texture.LevelViews.Length == 0)
            {
                if (IsFirstFault(name))
                    ProcessLog.One.Error(
                        $"The pass {name} draws into texture {target.Texture.Id}, which is gone or not placed."
                    );

                return false;
            }

            VkExtent3D extent = GetExtent(texture, 0);
            width = extent.width;
            height = extent.height;
            attachment = new VkRenderingAttachmentInfo
            {
                imageView = texture.LevelViews[0],
                imageLayout = layout,
                loadOp = target.Load.ToVulkan(),
                storeOp = VkAttachmentStoreOp.Store,
            };

            return true;
        }
    }

    // The group size is that of the pass's shader, or one for a pass without a shader. A command that names a resource
    // that left the heap is lost, and logged.
    private void Run(VkCommandBuffer cmd, string pass, in GpuCommand command, (uint X, uint Y, uint Z) groupSize)
    {
        VkDeviceApi api = device.Api;
        switch (command.Kind)
        {
            case GpuCommandKind.PushConstants:
            {
                GpuConstants constants = command.Constants;
                api.vkCmdPushConstants(
                    cmd,
                    heap.PipelineLayout,
                    VulkanHeap.PushStages,
                    0,
                    VulkanHeap.ConstantsBytes,
                    &constants
                );

                break;
            }

            case GpuCommandKind.Dispatch:
                api.vkCmdDispatch(cmd, command.X, command.Y, command.Z);

                break;
            case GpuCommandKind.DispatchThreads:
                api.vkCmdDispatch(
                    cmd,
                    (command.X + groupSize.X - 1) / groupSize.X,
                    (command.Y + groupSize.Y - 1) / groupSize.Y,
                    (command.Z + groupSize.Z - 1) / groupSize.Z
                );

                break;
            case GpuCommandKind.DispatchIndirect:
                if (resources.Buffers[command.Id] is { } arguments)
                    api.vkCmdDispatchIndirect(cmd, arguments.Buffer, command.Offset);
                else
                    LogMissing(pass, command);

                break;
            case GpuCommandKind.SetScissor:
                api.vkCmdSetScissor(cmd, (int)command.X, (int)command.Y, command.Z, command.W);

                break;
            case GpuCommandKind.BindIndexBuffer:
                if (resources.Buffers[command.Id] is { } indices)
                    api.vkCmdBindIndexBuffer(cmd, indices.Buffer, 0, VkIndexType.Uint32);
                else
                    LogMissing(pass, command);

                break;
            case GpuCommandKind.DrawIndexed:
                api.vkCmdDrawIndexed(cmd, command.X, 1, command.Z, 0, 0);

                break;
            case GpuCommandKind.Draw:
                api.vkCmdDraw(cmd, command.X, 1, 0, 0);

                break;
            case GpuCommandKind.DrawIndirectCount:
            case GpuCommandKind.DrawIndexedIndirectCount:
                if (resources.Buffers[command.Id] is not { } draws || resources.Buffers[command.Id2] is not { } count)
                    LogMissing(pass, command);
                else if (command.Kind == GpuCommandKind.DrawIndirectCount)
                    api.vkCmdDrawIndirectCount(
                        cmd,
                        draws.Buffer,
                        command.Offset,
                        count.Buffer,
                        command.Offset2,
                        command.X,
                        command.Y
                    );
                else
                    api.vkCmdDrawIndexedIndirectCount(
                        cmd,
                        draws.Buffer,
                        command.Offset,
                        count.Buffer,
                        command.Offset2,
                        command.X,
                        command.Y
                    );

                break;
            case GpuCommandKind.CopyBuffer:
                if (resources.Buffers[command.Id] is { } source && resources.Buffers[command.Id2] is { } destination)
                {
                    VkBufferCopy region = new()
                    {
                        srcOffset = command.Offset,
                        dstOffset = command.Offset2,
                        size = command.Size,
                    };
                    api.vkCmdCopyBuffer(cmd, source.Buffer, destination.Buffer, 1, &region);
                }
                else
                    LogMissing(pass, command);

                break;
            case GpuCommandKind.CopyBufferToTexture:
                if (resources.Buffers[command.Id] is { } from && resources.Textures[command.Id2] is { } into)
                {
                    VkBufferImageCopy region = new()
                    {
                        bufferOffset = command.Offset,
                        imageSubresource = GetLayers(into, command.X),
                        imageExtent = GetExtent(into, command.X),
                    };
                    api.vkCmdCopyBufferToImage(
                        cmd,
                        from.Buffer,
                        into.Image,
                        VkImageLayout.TransferDstOptimal,
                        1,
                        &region
                    );
                }
                else
                    LogMissing(pass, command);

                break;
            case GpuCommandKind.CopyTextureToBuffer:
                if (resources.Textures[command.Id] is { } read && resources.Buffers[command.Id2] is { } to)
                {
                    VkBufferImageCopy region = new()
                    {
                        imageSubresource = GetLayers(read, 0),
                        imageExtent = GetExtent(read, 0),
                    };
                    api.vkCmdCopyImageToBuffer(
                        cmd,
                        read.Image,
                        VkImageLayout.TransferSrcOptimal,
                        to.Buffer,
                        1,
                        &region
                    );
                }
                else
                    LogMissing(pass, command);

                break;
            case GpuCommandKind.CopyTexture:
                if (
                    resources.Textures[command.Id] is { } copiedFrom
                    && resources.Textures[command.Id2] is { } copiedInto
                )
                {
                    VkImageCopy region = new()
                    {
                        srcSubresource = GetLayers(copiedFrom, 0),
                        dstSubresource = GetLayers(copiedInto, 0),
                        extent = GetExtent(copiedFrom, 0),
                    };
                    api.vkCmdCopyImage(
                        cmd,
                        copiedFrom.Image,
                        VkImageLayout.TransferSrcOptimal,
                        copiedInto.Image,
                        VkImageLayout.TransferDstOptimal,
                        1,
                        &region
                    );
                }
                else
                    LogMissing(pass, command);

                break;
            case GpuCommandKind.BlitTexture:
                if (resources.Textures[command.Id] is { } blitted && resources.Textures[command.Id2] is { } over)
                {
                    VkExtent3D sourceExtent = GetExtent(blitted, 0);
                    VkExtent3D targetExtent = GetExtent(over, 0);
                    VkImageBlit region = new()
                    {
                        srcSubresource = GetLayers(blitted, 0),
                        dstSubresource = GetLayers(over, 0),
                    };
                    region.srcOffsets[1] = new VkOffset3D((int)sourceExtent.width, (int)sourceExtent.height, 1);

                    // Over the part the command names, x over y in its second offset and width over height in its
                    // size, or over all of the target when the size is 0.
                    (int x, int y) = ((int)(command.Offset2 >> 32), (int)(command.Offset2 & uint.MaxValue));
                    (int width, int height) =
                        command.Size == 0
                            ? ((int)targetExtent.width, (int)targetExtent.height)
                            : ((int)(command.Size >> 32), (int)(command.Size & uint.MaxValue));
                    region.dstOffsets[0] = new VkOffset3D(x, y, 0);
                    region.dstOffsets[1] = new VkOffset3D(x + width, y + height, 1);
                    api.vkCmdBlitImage(
                        cmd,
                        blitted.Image,
                        VkImageLayout.TransferSrcOptimal,
                        over.Image,
                        VkImageLayout.TransferDstOptimal,
                        1,
                        &region,
                        // The filter of the blit, a TextureFilter, in the command's first number.
                        command.X == (uint)TextureFilter.Nearest
                            ? VkFilter.Nearest
                            : VkFilter.Linear
                    );
                }
                else
                    LogMissing(pass, command);

                break;
            case GpuCommandKind.FillBuffer:
                if (resources.Buffers[command.Id] is { } filled)
                    api.vkCmdFillBuffer(cmd, filled.Buffer, 0, ulong.MaxValue, 0);
                else
                    LogMissing(pass, command);

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(command), command.Kind, "There is no such command.");
        }
    }
}

/// <summary>
/// How <see cref="VulkanRecorder"/> records a pass of the prepared frame.
/// </summary>
internal enum Recording : byte
{
    Recorded,

    /// <summary>
    /// Only the clears of a draw pass whose shaders are not built yet, so that what it clears is still cleared.
    /// </summary>
    /// <remarks>
    /// The pass uses its targets alone.
    /// </remarks>
    ClearsOnly,

    LeftOut,
}
