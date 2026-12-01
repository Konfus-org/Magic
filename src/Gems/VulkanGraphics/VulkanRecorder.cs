using System.Text;
using Magic.Assets;
using Magic.Debugging;
using Magic.Graphics;
using Vortice.Vulkan;

namespace Magic.VulkanGraphics;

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

    /// <summary>
    /// The pipeline and group size of each pass of the frame, and how the pass is recorded.
    /// </summary>
    private readonly List<(GpuPipeline Pipeline, (uint X, uint Y, uint Z) GroupSize, Recording Recording)> _bound = [];

    /// <summary>
    /// Finds the pipeline of each pass of the frame, and how each pass is recorded.
    /// </summary>
    /// <remarks>
    /// A pass whose shaders are not built yet is left out, and what it writes keeps what it held. A draw pass of those
    /// still clears the targets that it loads with <see cref="TargetLoad.Clear"/>, as a later pass can keep what the
    /// clear wrote. Call it before <see cref="IsRecorded"/>, <see cref="IsClearOnly"/>, <see cref="LeaveOut"/> and
    /// <see cref="Record"/>.
    /// </remarks>
    public void Prepare(in GpuCommands commands)
    {
        _bound.Clear();
        foreach (GpuPass pass in commands.Passes.Span)
        {
            VulkanShader? shader = pass.Shader is { } entry ? shaders.Get(entry) : null;
            GpuPipeline pipeline =
                pass.DrawShaders is { } drawn ? shaders.Get(drawn, pass.Targets)
                : pass.BoundShader is { } bound ? shaders.Get(bound)
                : shader?.Pipeline ?? GpuPipeline.None;
            Recording recording =
                pass.Kind == GpuPassKind.Transfer || !pipeline.IsNone ? Recording.Recorded
                : pass.Kind == GpuPassKind.Draw && IsClearing(pass.Targets) ? Recording.ClearsOnly
                : Recording.LeftOut;
            _bound.Add((pipeline, shader?.GroupSize ?? (1, 1, 1), recording));
        }
    }

    /// <summary>
    /// Whether pass <paramref name="passIndex"/> of the prepared frame is recorded in full.
    /// </summary>
    public bool IsRecorded(int passIndex) => _bound[passIndex].Recording == Recording.Recorded;

    /// <summary>
    /// Whether pass <paramref name="passIndex"/> of the prepared frame records only the clears of its targets, so
    /// that it uses its targets alone.
    /// </summary>
    public bool IsClearOnly(int passIndex) => _bound[passIndex].Recording == Recording.ClearsOnly;

    /// <summary>
    /// Leaves out pass <paramref name="passIndex"/> of the prepared frame, such as a pass that uses a texture with no
    /// memory.
    /// </summary>
    public void LeaveOut(int passIndex) => _bound[passIndex] = _bound[passIndex] with { Recording = Recording.LeftOut };

    /// <summary>
    /// Records the prepared frame's passes, batch by batch, and gives how many barrier calls it put in.
    /// </summary>
    public int Record(VulkanFrames.Frame frame, in GpuCommands commands)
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
            for (int i = 0; i < batch.Length; i++)
            {
                Recording recording = _bound[first + i].Recording;
                if (recording == Recording.Recorded)
                    AddBarriers(batch[i].Uses.Span);
                else if (recording == Recording.ClearsOnly)
                    AddTargetBarriers(batch[i].Uses.Span);
            }

            if (Flush(cmd))
                barrierCalls++;

            for (int i = 0; i < batch.Length; i++)
            {
                (GpuPipeline pipeline, (uint X, uint Y, uint Z) groupSize, Recording recording) = _bound[first + i];
                if (recording == Recording.Recorded)
                    RecordPass(frame, batch[i], pipeline, groupSize, first + i);
                else if (recording == Recording.ClearsOnly)
                    RecordClears(cmd, batch[i]);
            }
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
        AddBufferBarrier(from, GpuAccess.CopySource);
        AddBufferBarrier(to, GpuAccess.CopyDestination);
        Flush(cmd);
        VkBufferCopy region = new() { size = bytes };
        device.Api.vkCmdCopyBuffer(cmd, from.Buffer, to.Buffer, 1, &region);
    }

    /// <summary>
    /// Whether a draw into <paramref name="targets"/> clears any of them. A discard writes nothing, so it does not
    /// count.
    /// </summary>
    private static bool IsClearing(in GpuRenderTargets targets)
    {
        foreach (GpuTarget color in targets.Colors)
        {
            if (color.Load == TargetLoad.Clear)
                return true;
        }

        return targets.Depth is { Load: TargetLoad.Clear };
    }

    private static bool IsSameRead(GpuAccess before, GpuAccess access) => before == access && access.IsSharedRead();

    private static VkImageSubresourceRange GetRange(VulkanTexture texture) =>
        new(texture.Description.Format.ToAspect(), 0, (uint)texture.Description.Levels, 0, 1);

    /// <summary>
    /// Logs that a copy was not recorded because a resource it names has left the heap, so its data is lost.
    /// </summary>
    private static void LogMissing(string kind, in GpuCommand command) =>
        Log.Error(
            $"A {kind} of {command.Size} bytes from {command.Id} to {command.Id2} names a resource that has left the heap."
        );

    private static VkImageSubresourceLayers GetLayers(VulkanTexture texture, uint level) =>
        new(texture.Description.Format.ToAspect(), level, 0, 1);

    private static VkExtent3D GetExtent(VulkanTexture texture, uint level) =>
        new(
            Math.Max(1u, (uint)texture.Description.Width >> (int)level),
            Math.Max(1u, (uint)texture.Description.Height >> (int)level),
            Math.Max(1u, (uint)texture.Description.Depth >> (int)level)
        );

    /// <summary>
    /// Records one pass whose barriers are in: a debug group with a timestamp at each end, and its commands.
    /// </summary>
    private void RecordPass(
        VulkanFrames.Frame frame,
        in GpuPass pass,
        GpuPipeline pipeline,
        (uint X, uint Y, uint Z) groupSize,
        int passIndex
    )
    {
        VkCommandBuffer cmd = frame.CommandBuffer;
        VkDeviceApi api = device.Api;
        BeginGroup(cmd, pass.Name);
        frame.WriteTimestamp(pass.Name, passIndex);
        bool isDrawing = pass.Kind == GpuPassKind.Draw && BeginRendering(cmd, pass);
        VulkanPipeline? made = resources.Pipelines[pipeline.Id];
        if (made is not null)
            api.vkCmdBindPipeline(cmd, made.BindPoint, made.Pipeline);

        if (pass.BoundShader is not { } boundShader)
            RunAll(frame, pass, groupSize);
        else
        {
            if (made is not null && Bind(frame, boundShader, made))
                RunAll(frame, pass, groupSize);

            // The heap's set again, which the bound shader's sets replaced.
            api.vkCmdBindDescriptorSets(cmd, VkPipelineBindPoint.Compute, heap.PipelineLayout, 0, heap.Set);
        }

        if (isDrawing)
            api.vkCmdEndRendering(cmd);

        frame.WriteTimestamp(pass.Name, passIndex);
        EndGroup(cmd);
    }

    /// <summary>
    /// Records only the clears of a draw pass whose shaders are not built yet: its rendering begins, with the loads of
    /// its targets, and ends with no draw.
    /// </summary>
    private void RecordClears(VkCommandBuffer cmd, in GpuPass pass)
    {
        BeginGroup(cmd, $"{pass.Name} (clear only)");
        if (BeginRendering(cmd, pass))
            device.Api.vkCmdEndRendering(cmd);

        EndGroup(cmd);
    }

    private void BeginGroup(VkCommandBuffer cmd, string name)
    {
        if (!device.HasDebugUtils)
            return;

        int bytes = Encoding.UTF8.GetByteCount(name);
        byte* label = stackalloc byte[bytes + 1];
        Encoding.UTF8.GetBytes(name, new Span<byte>(label, bytes));
        label[bytes] = 0;
        VkDebugUtilsLabelEXT info = new() { pLabelName = label };
        device.InstanceApi.vkCmdBeginDebugUtilsLabelEXT(cmd, &info);
    }

    private void EndGroup(VkCommandBuffer cmd)
    {
        if (device.HasDebugUtils)
            device.InstanceApi.vkCmdEndDebugUtilsLabelEXT(cmd);
    }

    /// <summary>
    /// Adds the barriers that <paramref name="uses"/> need, from what each resource was last used as.
    /// </summary>
    private void AddBarriers(ReadOnlySpan<GpuUse> uses)
    {
        foreach (GpuUse use in uses)
        {
            if (use.IsTexture)
            {
                if (resources.Textures[use.Id] is { } texture)
                    AddImageBarrier(texture, use.Level, use.Access);
                else
                    Log.Warn($"A pass uses texture {use.Id}, which is gone.");
            }
            else if (resources.Buffers[use.Id] is { } buffer)
            {
                AddBufferBarrier(buffer, use.Access);
            }
            else
            {
                Log.Warn($"A pass uses buffer {use.Id}, which is gone.");
            }
        }
    }

    /// <summary>
    /// Adds the barriers that the target uses among <paramref name="uses"/> need: those of a pass that records only its
    /// clears.
    /// </summary>
    private void AddTargetBarriers(ReadOnlySpan<GpuUse> uses)
    {
        foreach (GpuUse use in uses)
        {
            if (use.Access is GpuAccess.ColorTarget or GpuAccess.DepthTarget)
                AddBarriers([use]);
        }
    }

    private void AddBufferBarrier(VulkanBuffer buffer, GpuAccess access)
    {
        GpuAccess before = buffer.Access;
        buffer.Access = access;
        if (IsSameRead(before, access))
            return;

        (VkPipelineStageFlags2 beforeStages, VkAccessFlags2 beforeAccess) = before.ToStageAndAccess();
        (VkPipelineStageFlags2 afterStages, VkAccessFlags2 afterAccess) = access.ToStageAndAccess();
        _bufferBarriers.Add(
            new VkBufferMemoryBarrier2(buffer.Buffer, beforeStages, beforeAccess, afterStages, afterAccess)
        );
    }

    /// <summary>
    /// Adds a barrier for one level, or for each run of levels last used alike, from their last use and its layout.
    /// </summary>
    /// <remarks>
    /// A read after the same read needs no barrier.
    /// </remarks>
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
                VkImageSubresourceRange range = GetRange(texture) with
                {
                    baseMipLevel = (uint)runStart,
                    levelCount = (uint)(i - runStart + 1),
                };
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

    /// <summary>
    /// Puts in the barriers added, as one call; false when there are none.
    /// </summary>
    private bool Flush(VkCommandBuffer cmd)
    {
        if (_bufferBarriers.Count == 0 && _imageBarriers.Count == 0)
            return false;

        Span<VkBufferMemoryBarrier2> buffers = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(
            _bufferBarriers
        );
        Span<VkImageMemoryBarrier2> images = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_imageBarriers);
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

    /// <summary>
    /// Begins drawing into the pass's targets, with a viewport and scissor that cover them; false when a target is
    /// gone, which skips the pass's draws.
    /// </summary>
    private bool BeginRendering(VkCommandBuffer cmd, in GpuPass pass)
    {
        GpuRenderTargets targets = pass.Targets;
        if (targets.Colors.Length > MaxTargets)
        {
            Log.Error($"The pass {pass.Name} draws into {targets.Colors.Length} targets; at most {MaxTargets} can be.");

            return false;
        }

        VkRenderingAttachmentInfo* colors = stackalloc VkRenderingAttachmentInfo[MaxTargets];
        uint width = 0;
        uint height = 0;
        string name = pass.Name;
        for (int i = 0; i < targets.Colors.Length; i++)
        {
            if (!TryAttach(targets.Colors[i], VkImageLayout.ColorAttachmentOptimal, out colors[i]))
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
            Log.Error($"The pass {pass.Name} draws into nothing.");

            return false;
        }

        VkRenderingInfo rendering = new()
        {
            renderArea = new VkRect2D(0, 0, width, height),
            layerCount = 1,
            colorAttachmentCount = (uint)targets.Colors.Length,
            pColorAttachments = colors,
            pDepthAttachment = targets.Depth is null ? null : &depth,
        };
        device.Api.vkCmdBeginRendering(cmd, &rendering);
        SetViewport(cmd, 0, 0, width, height);
        device.Api.vkCmdSetScissor(cmd, 0, 0, width, height);

        return true;

        // The attachment over a target's level, cleared to zero if it clears; the pass is the level's size.
        bool TryAttach(in GpuTarget target, VkImageLayout layout, out VkRenderingAttachmentInfo attachment)
        {
            attachment = default;
            if (resources.Textures[target.Texture.Id] is not { } texture || target.Level >= texture.LevelViews.Length)
            {
                Log.Error($"The pass {name} draws into texture {target.Texture.Id}, which is gone or not placed.");

                return false;
            }

            VkExtent3D extent = GetExtent(texture, (uint)target.Level);
            width = extent.width;
            height = extent.height;
            attachment = new VkRenderingAttachmentInfo
            {
                imageView = texture.LevelViews[target.Level],
                imageLayout = layout,
                loadOp = target.Load.ToVulkan(),
                storeOp = VkAttachmentStoreOp.Store,
            };

            return true;
        }
    }

    /// <summary>
    /// Sets a viewport with +Y up.
    /// </summary>
    /// <remarks>
    /// Vulkan's viewport grows downward, so it is flipped. This keeps clockwise triangles clockwise.
    /// </remarks>
    private void SetViewport(VkCommandBuffer cmd, uint x, uint y, uint width, uint height) =>
        device.Api.vkCmdSetViewport(cmd, x, y + height, width, -(float)height, 0, 1);

    private void RunAll(VulkanFrames.Frame frame, in GpuPass pass, (uint X, uint Y, uint Z) groupSize)
    {
        foreach (GpuCommand command in pass.Commands.Span)
        {
            Run(frame, command, groupSize);
        }
    }

    /// <summary>
    /// Writes a bound shader's resources into new sets of the frame's pool and binds them; false, and nothing bound,
    /// when a resource or the pool's room is missing.
    /// </summary>
    private bool Bind(VulkanFrames.Frame frame, in BoundShader shader, VulkanPipeline pipeline)
    {
        VkDeviceApi api = device.Api;
        int sets = pipeline.SetLayouts.Length;
        VkDescriptorSet* allocated = stackalloc VkDescriptorSet[sets];
        fixed (VkDescriptorSetLayout* layouts = pipeline.SetLayouts)
        {
            VkDescriptorSetAllocateInfo allocateInfo = new()
            {
                descriptorPool = frame.Descriptors,
                descriptorSetCount = (uint)sets,
                pSetLayouts = layouts,
            };
            VkResult result = api.vkAllocateDescriptorSets(&allocateInfo, allocated);
            if (result != VkResult.Success)
            {
                Log.Error($"The frame has no room for the sets of {shader.EntryPoint}: {result}.");

                return false;
            }
        }

        int count = shader.Bindings.Length;
        VkWriteDescriptorSet* writes = stackalloc VkWriteDescriptorSet[count];
        VkDescriptorImageInfo* images = stackalloc VkDescriptorImageInfo[count];
        VkDescriptorBufferInfo* buffers = stackalloc VkDescriptorBufferInfo[count];
        for (int i = 0; i < count; i++)
        {
            GpuBinding binding = shader.Bindings[i];
            writes[i] = new VkWriteDescriptorSet
            {
                dstSet = allocated[binding.Set],
                dstBinding = binding.Slot,
                descriptorCount = 1,
                descriptorType = binding.Kind.ToVulkan(),
                pImageInfo = &images[i],
                pBufferInfo = &buffers[i],
            };
            VulkanTexture? texture = binding.Kind is GpuBindingKind.Texture or GpuBindingKind.StorageTexture
                ? resources.Textures[binding.Id]
                : null;
            if (binding.Kind == GpuBindingKind.Sampler && resources.Samplers[binding.Id] is { } sampler)
            {
                images[i] = new VkDescriptorImageInfo { sampler = sampler };
            }
            else if (binding.Kind == GpuBindingKind.Constants && resources.Buffers[binding.Id] is { } buffer)
            {
                buffers[i] = new VkDescriptorBufferInfo
                {
                    buffer = buffer.Buffer,
                    offset = binding.Offset,
                    range = binding.Size,
                };
            }
            else if (texture is not null)
            {
                bool isRead = binding.Kind == GpuBindingKind.Texture;
                images[i] = new VkDescriptorImageInfo
                {
                    imageView = texture.View,
                    imageLayout = isRead ? VkImageLayout.ShaderReadOnlyOptimal : VkImageLayout.General,
                };
            }
            else
            {
                Log.Error($"{shader.EntryPoint} is left out: its {binding.Kind} {binding.Id} is not in the heap.");

                return false;
            }
        }

        api.vkUpdateDescriptorSets((uint)count, writes, 0, null);
        api.vkCmdBindDescriptorSets(
            frame.CommandBuffer,
            VkPipelineBindPoint.Compute,
            pipeline.Layout,
            0,
            (uint)sets,
            allocated,
            0,
            null
        );

        return true;
    }

    /// <summary>
    /// Records <paramref name="command"/>, a dispatch of threads in groups of <paramref name="groupSize"/>: the group
    /// size of the pass's shader, or one for a pass without a shader.
    /// </summary>
    private void Run(VulkanFrames.Frame frame, in GpuCommand command, (uint X, uint Y, uint Z) groupSize)
    {
        VkCommandBuffer cmd = frame.CommandBuffer;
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

                break;
            case GpuCommandKind.SetScissor:
                api.vkCmdSetScissor(cmd, (int)command.X, (int)command.Y, command.Z, command.W);
                break;
            case GpuCommandKind.BindIndexBuffer:
                if (resources.Buffers[command.Id] is { } indices)
                    api.vkCmdBindIndexBuffer(cmd, indices.Buffer, 0, VkIndexType.Uint32);

                break;
            case GpuCommandKind.DrawIndexed:
                api.vkCmdDrawIndexed(cmd, command.X, 1, command.Z, 0, 0);
                break;
            case GpuCommandKind.DrawIndirectCount:
                if (resources.Buffers[command.Id] is { } plain && resources.Buffers[command.Id2] is { } plainCount)
                {
                    api.vkCmdDrawIndirectCount(
                        cmd,
                        plain.Buffer,
                        command.Offset,
                        plainCount.Buffer,
                        command.Offset2,
                        command.X,
                        command.Y
                    );
                }

                break;
            case GpuCommandKind.DrawIndexedIndirectCount:
                if (resources.Buffers[command.Id] is { } indexed && resources.Buffers[command.Id2] is { } indexedCount)
                {
                    api.vkCmdDrawIndexedIndirectCount(
                        cmd,
                        indexed.Buffer,
                        command.Offset,
                        indexedCount.Buffer,
                        command.Offset2,
                        command.X,
                        command.Y
                    );
                }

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
                    LogMissing("CopyBuffer", command);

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
                    LogMissing("CopyBufferToTexture", command);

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
                    LogMissing("CopyTextureToBuffer", command);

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
                    LogMissing("CopyTexture", command);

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
                        ((TextureFilter)command.X).ToVulkan()
                    );
                }

                break;
            case GpuCommandKind.FillBuffer:
                if (resources.Buffers[command.Id] is { } filled)
                    api.vkCmdFillBuffer(cmd, filled.Buffer, 0, ulong.MaxValue, 0);

                break;
            case GpuCommandKind.BuildAcceleration:
                if (resources.Accelerations[command.Id] is { } acceleration)
                    Build(frame, acceleration, command.X);
                else
                    Log.Warn($"Acceleration structure {command.Id} is gone and is not built.");

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(command), command.Kind, "There is no such command.");
        }
    }

    /// <summary>
    /// Builds an acceleration structure between two barriers over all work.
    /// </summary>
    /// <remarks>
    /// The copies that filled its inputs land first, and what traces through it later waits for it. For a bottom-level
    /// structure, it then queries the compacted size, so that a later frame can compact it.
    /// </remarks>
    private void Build(VulkanFrames.Frame frame, VulkanAcceleration acceleration, uint instanceCount)
    {
        // A compacted copy is built already, over the same triangles, and has no scratch to build again with.
        if (acceleration.Scratch is not { } scratch)
            return;

        VkCommandBuffer cmd = frame.CommandBuffer;
        VkMemoryBarrier2 before = new()
        {
            srcStageMask = VkPipelineStageFlags2.AllCommands,
            srcAccessMask = VkAccessFlags2.MemoryWrite | VkAccessFlags2.MemoryRead,
            dstStageMask = VkPipelineStageFlags2.AccelerationStructureBuildKHR,
            dstAccessMask =
                VkAccessFlags2.AccelerationStructureReadKHR
                | VkAccessFlags2.AccelerationStructureWriteKHR
                | VkAccessFlags2.ShaderRead,
        };
        VkDependencyInfo beforeInfo = new() { memoryBarrierCount = 1, pMemoryBarriers = &before };
        device.Api.vkCmdPipelineBarrier2(cmd, &beforeInfo);

        int count = acceleration.Geometries.Length;
        VkAccelerationStructureBuildRangeInfoKHR[] ranges = new VkAccelerationStructureBuildRangeInfoKHR[count];
        for (int i = 0; i < count; i++)
        {
            uint primitives =
                acceleration.Type == VkAccelerationStructureTypeKHR.TopLevel
                    ? Math.Min(instanceCount, acceleration.PrimitiveCounts[i])
                    : acceleration.PrimitiveCounts[i];
            ranges[i] = new VkAccelerationStructureBuildRangeInfoKHR { primitiveCount = primitives };
        }

        fixed (VkAccelerationStructureGeometryKHR* geometries = acceleration.Geometries)
        fixed (VkAccelerationStructureBuildRangeInfoKHR* rangesPointer = ranges)
        {
            VkAccelerationStructureBuildGeometryInfoKHR info = new()
            {
                type = acceleration.Type,
                flags = VulkanAcceleration.GetBuildFlags(acceleration.Type),
                mode = VkBuildAccelerationStructureModeKHR.Build,
                dstAccelerationStructure = acceleration.Handle,
                geometryCount = (uint)count,
                pGeometries = geometries,
                scratchData = new VkDeviceOrHostAddressKHR { deviceAddress = scratch.Address },
            };
            VkAccelerationStructureBuildRangeInfoKHR* rangesList = rangesPointer;
            device.Api.vkCmdBuildAccelerationStructuresKHR(cmd, 1, &info, &rangesList);
        }

        VkMemoryBarrier2 after = new()
        {
            srcStageMask = VkPipelineStageFlags2.AccelerationStructureBuildKHR,
            srcAccessMask = VkAccessFlags2.AccelerationStructureWriteKHR,
            dstStageMask = VkPipelineStageFlags2.AllCommands,
            dstAccessMask = VkAccessFlags2.AccelerationStructureReadKHR | VkAccessFlags2.ShaderRead,
        };
        VkDependencyInfo afterInfo = new() { memoryBarrierCount = 1, pMemoryBarriers = &after };
        device.Api.vkCmdPipelineBarrier2(cmd, &afterInfo);
        if (acceleration.Type == VkAccelerationStructureTypeKHR.BottomLevel)
            frame.WriteCompactedSize(acceleration);
    }

    /// <summary>
    /// How a pass of the prepared frame is recorded.
    /// </summary>
    private enum Recording : byte
    {
        /// <summary>
        /// In full.
        /// </summary>
        Recorded,

        /// <summary>
        /// Only the clears of its targets: a draw pass whose shaders are not built yet, so that what it clears is
        /// still cleared.
        /// </summary>
        ClearsOnly,

        /// <summary>
        /// Not at all.
        /// </summary>
        LeftOut,
    }
}
