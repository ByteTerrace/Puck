using Puck.Shaders;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Messages;

namespace Puck.Vulkan;

/// <summary>
/// Implements <see cref="IGpuPipelineFactory"/> for Vulkan on its device context, the one factory every Vulkan pipeline
/// is created through, the presenter's blit included. A compute pipeline goes through
/// <see cref="IVulkanComputePipelineApi"/>, which maps each <see cref="GpuComputeBinding"/> to a
/// <c>VkDescriptorSetLayoutBinding</c> at the compute stage and takes the optional push-constant range. A graphics
/// pipeline goes through <see cref="IVulkanGraphicsPipelineApi"/>: it reads its vertex attributes from the description,
/// writes every color attachment of the render pass opaquely, tests and writes its depth attachment by the description's
/// comparison, draws a triangle list that culls the description's faces (a face is front when it appears counter-clockwise), and takes its viewport and scissor dynamically:
/// <see cref="VulkanGpuRecorder.BeginRenderPass"/> sets a negative-height viewport that points clip-space +y at the top
/// of the attachment, as Direct3D 12 does.
/// <para>A description with a layout (<see cref="GpuComputePipelineDescription.Layout"/>, and every
/// <see cref="GpuGraphicsPipelineDescription"/>) is created with the pipeline layout <see cref="VulkanPipelineLayouts"/>
/// creates from <see cref="VulkanGroupLayouts.Plan"/>: a set layout per planned set and the planned push range, which
/// the pipeline owns.</para>
/// <para>The context's services reach it only through their door (<see cref="GpuCreationDoor"/>), which holds the
/// logical device for each creation's whole length, naming included (<see cref="IVulkanDeviceContext.HoldDevice"/>), so
/// a recreation that destroys that device on another thread waits for it; one that began first refuses the creation with
/// <see cref="DeviceLostException"/>.</para>
/// </summary>
/// <param name="deviceContext">The device context whose current logical device creates every pipeline.</param>
/// <param name="computePipelineApi">The compute pipeline API.</param>
/// <param name="graphicsPipelineApi">The graphics pipeline API.</param>
/// <param name="allocator">The unmanaged allocator that marshals a planned layout's bindings.</param>
/// <param name="naming">The naming every created pipeline is handed to.</param>
/// <param name="reportsStatistics">Whether each compute pipeline's driver statistics are also written on standard error
/// as it is created (<see cref="VulkanPipelineStatistics.Report"/>): the device reports through its debug layers or a
/// capture tool. Every compute pipeline keeps its statistics (<see cref="IGpuComputePipeline.Statistics"/>) wherever
/// the device enabled <c>VK_KHR_pipeline_executable_properties</c>.</param>
public sealed class VulkanGpuPipelineFactory(IVulkanDeviceContext deviceContext, IVulkanComputePipelineApi computePipelineApi, IVulkanGraphicsPipelineApi graphicsPipelineApi, IAllocator allocator, GpuObjectNaming naming, bool reportsStatistics = false) : IGpuPipelineFactory {
    private const uint BlendFactorOne = 1;
    private const uint BlendFactorZero = 0;
    private const uint BlendOpAdd = 0;
    private const uint ColorComponentRgbaBits = 0x0000000F;
    private const uint CullModeBack = 2;
    private const uint CullModeFront = 1;
    private const uint CullModeNone = 0;
    private const uint DynamicStateScissor = 1;
    private const uint DynamicStateViewport = 0;
    private const uint False = 0;
    private const uint FrontFaceCounterClockwise = 0;
    private const uint PolygonModeFill = 0;
    private const uint PrimitiveTopologyTriangleList = 3;
    private const uint SampleCount1Bit = 0x00000001;
    private const uint StructureTypePipelineDepthStencilStateCreateInfo = 25;
    private const uint StructureTypePipelineMultisampleStateCreateInfo = 24;
    private const uint StructureTypePipelineRasterizationStateCreateInfo = 23;
    private const uint True = 1;
    private const uint VertexInputRateVertex = 0;

    private VulkanGroupPipelineLayout CreateGroupLayouts(VulkanDeviceCommands device, GpuPipelineLayoutDescription description) {
        VulkanPipelineLayouts.Create(
            allocator: allocator,
            device: device,
            groups: VulkanGroupLayouts.Plan(description: description),
            layouts: out var layouts
        ).ThrowIfFailed(device: device, operation: "vkCreatePipelineLayout");

        return layouts!;
    }

    /// <summary>Converts a depth comparison to its <c>VkCompareOp</c>.</summary>
    /// <param name="compare">The comparison.</param>
    /// <returns>The <c>VkCompareOp</c> value.</returns>
    public static uint ToVkCompareOp(GpuDepthCompare compare) => compare switch {
        GpuDepthCompare.Less => 1U,
        GpuDepthCompare.Equal => 2U,
        GpuDepthCompare.LessOrEqual => 3U,
        GpuDepthCompare.Greater => 4U,
        GpuDepthCompare.GreaterOrEqual => 6U,
        GpuDepthCompare.Always => 7U,
        _ => throw new ArgumentOutOfRangeException(
            actualValue: compare,
            message: "The depth comparison is not defined.",
            paramName: nameof(compare)
        ),
    };
    /// <inheritdoc/>
    public IGpuComputePipeline Create(IGpuShaderModule computeShaderModule, GpuComputePipelineDescription description, in GpuObjectName name) {
        var logicalDevice = deviceContext.LogicalDevice;
        var pipeline = CreateCompute(
            computeShaderModule: computeShaderModule,
            description: description,
            logicalDevice: logicalDevice
        );

        naming.Name(
            handle: pipeline.Handle,
            kind: GpuObjectKind.Pipeline,
            name: in name
        );

        if (reportsStatistics && (pipeline.Statistics is { } statistics)) {
            VulkanPipelineStatistics.Report(
                name: name.ToString(),
                statistics: statistics
            );
        }

        return pipeline;
    }

    private VulkanGpuComputePipeline CreateCompute(VulkanLogicalDevice logicalDevice, IGpuShaderModule computeShaderModule, GpuComputePipelineDescription description) {
        ArgumentNullException.ThrowIfNull(computeShaderModule);
        ArgumentNullException.ThrowIfNull(description);

        var device = logicalDevice.Commands;

        if (description.Layout is not null) {
            var groups = CreateGroupLayouts(
                description: description.RequireLayout(),
                device: device
            );
            var groupResult = computePipelineApi.CreateComputePipeline(
                descriptorSetLayoutHandle: out _,
                pipelineHandle: out var groupPipeline,
                pipelineLayoutHandle: out _,
                request: new VulkanComputePipelineCreateRequest(
                    DescriptorBindings: [],
                    Device: device,
                    PipelineCache: logicalDevice.PipelineCache,
                    PipelineLayoutHandle: groups.PipelineLayoutHandle,
                    PushConstantSize: 0,
                    PushConstantStageFlags: 0,
                    ShaderModuleHandle: computeShaderModule.Handle,
                    CaptureStatistics: VulkanPipelineStatistics.IsAvailable(device: device)
                )
            );

            if (!groupResult.IsSuccess()) {
                VulkanPipelineLayouts.Destroy(
                    device: device,
                    layouts: groups
                );
            }

            groupResult.ThrowIfFailed(device: device, operation: "vkCreateComputePipelines");

            return new VulkanGpuComputePipeline(
                api: computePipelineApi,
                descriptorSetLayoutHandle: 0,
                device: device,
                groupLayoutHandles: groups.SetLayoutHandles,
                layoutHandle: groups.PipelineLayoutHandle,
                pipelineHandle: groupPipeline,
                setGroups: logicalDevice.SetGroups,
                statistics: VulkanPipelineStatistics.Read(device: device, pipelineHandle: groupPipeline),
                labels: logicalDevice.PipelineLabels,
                label: description.Name
            );
        }

        var bindings = description.Bindings;
        var pushConstantBinding = description.PushConstantBinding;

        ArgumentNullException.ThrowIfNull(bindings);
        GpuComputeBinding.ValidateSet(bindings: bindings);

        var descriptorBindings = new VkDescriptorSetLayoutBinding[bindings.Count];

        for (var index = 0; (index < bindings.Count); index++) {
            descriptorBindings[index] = new VkDescriptorSetLayoutBinding {
                Binding = bindings[index].Binding,
                DescriptorCount = bindings[index].Count,
                // Both buffer kinds (read-only and read-write) are a Vulkan storage buffer; the distinction only matters
                // to the Direct3D 12 SRV/UAV split.
                DescriptorType = ((bindings[index].Kind == GpuBindingKind.StorageImage)
                    ? VulkanDescriptorType.StorageImage
                    : VulkanDescriptorType.StorageBuffer),
                StageFlags = ((uint)GpuShaderStage.Compute),
            };
        }

        computePipelineApi.CreateComputePipeline(
            request: new VulkanComputePipelineCreateRequest(
                Device: device,
                ShaderModuleHandle: computeShaderModule.Handle,
                DescriptorBindings: descriptorBindings,
                PipelineCache: logicalDevice.PipelineCache,
                PushConstantSize: (pushConstantBinding?.Size ?? 0u),
                PushConstantStageFlags: ((uint)(pushConstantBinding?.StageFlags ?? GpuShaderStage.None)),
                CaptureStatistics: VulkanPipelineStatistics.IsAvailable(device: device)
            ),
            descriptorSetLayoutHandle: out var setLayout,
            pipelineLayoutHandle: out var pipelineLayout,
            pipelineHandle: out var pipeline
        ).ThrowIfFailed(device: device, operation: "vkCreateComputePipelines");

        return new VulkanGpuComputePipeline(
            api: computePipelineApi,
            descriptorSetLayoutHandle: setLayout,
            device: device,
            layoutHandle: pipelineLayout,
            pipelineHandle: pipeline,
            statistics: VulkanPipelineStatistics.Read(device: device, pipelineHandle: pipeline),
            labels: logicalDevice.PipelineLabels,
            label: description.Name
        );
    }

    /// <inheritdoc/>
    public IGpuPipeline Create(
        IGpuRenderPass renderPass,
        IGpuShaderModule vertexShaderModule,
        IGpuShaderModule? fragmentShaderModule,
        GpuGraphicsPipelineDescription description,
        in GpuObjectName name
    ) {
        // Refused before the device is read: a description its render pass cannot take never reaches the device.
        ArgumentNullException.ThrowIfNull(description);
        description.ValidateAgainst(renderPass: renderPass);

        var logicalDevice = deviceContext.LogicalDevice;
        var pipeline = CreateGraphics(
            description: description,
            fragmentShaderModule: fragmentShaderModule,
            logicalDevice: logicalDevice,
            renderPass: renderPass,
            vertexShaderModule: vertexShaderModule
        );

        naming.Name(
            handle: pipeline.Handle,
            kind: GpuObjectKind.Pipeline,
            name: in name
        );

        return pipeline;
    }

    private VulkanGraphicsPipeline CreateGraphics(VulkanLogicalDevice logicalDevice, IGpuRenderPass renderPass, IGpuShaderModule vertexShaderModule, IGpuShaderModule? fragmentShaderModule, GpuGraphicsPipelineDescription description) {
        var pass = ((VulkanGpuRenderPass)renderPass);
        var vertexShader = ((VulkanShaderModule)vertexShaderModule);
        var fragmentShader = ((VulkanShaderModule?)fragmentShaderModule);

        if (ShaderStage.Vertex != vertexShader.Stage) {
            throw new InvalidOperationException(message: "Graphics-pipeline creation requires a vertex shader module.");
        }

        if ((fragmentShader is not null) && (ShaderStage.Fragment != fragmentShader.Stage)) {
            throw new InvalidOperationException(message: "Graphics-pipeline creation requires a fragment shader module.");
        }

        var vertexInput = description.VertexInput;

        if (
            (vertexInput.Attributes.Count > 0) &&
            (vertexInput.StrideBytes == 0)
        ) {
            throw new ArgumentException(
                message: "A vertex input layout with attributes requires a non-zero stride.",
                paramName: nameof(description)
            );
        }

        var vertexAttributes = new VkVertexInputAttributeDescription[vertexInput.Attributes.Count];

        for (var index = 0; (index < vertexAttributes.Length); index++) {
            var attribute = vertexInput.Attributes[index];

            vertexAttributes[index] = new VkVertexInputAttributeDescription {
                Binding = 0,
                Format = ToVkVertexFormat(format: attribute.Format),
                Location = attribute.Location,
                Offset = attribute.OffsetBytes,
            };
        }

        // Every color attachment is written opaquely: a fragment replaces the texel.
        var blendAttachments = new VkPipelineColorBlendAttachmentState[pass.Description.Colors.Count];

        for (var index = 0; (index < blendAttachments.Length); index++) {
            blendAttachments[index] = new VkPipelineColorBlendAttachmentState(
                blendEnable: 0,
                colorWriteMask: ColorComponentRgbaBits
            ) {
                AlphaBlendOp = BlendOpAdd,
                ColorBlendOp = BlendOpAdd,
                DstAlphaBlendFactor = BlendFactorZero,
                DstColorBlendFactor = BlendFactorZero,
                SrcAlphaBlendFactor = BlendFactorOne,
                SrcColorBlendFactor = BlendFactorOne,
            };
        }

        var groups = CreateGroupLayouts(
            description: description.RequireLayout(),
            device: logicalDevice.Commands
        );
        var result = graphicsPipelineApi.CreateGraphicsPipeline(
            pipelineHandle: out var pipelineHandle,
            request: new VulkanGraphicsPipelineCreateRequest(
                ColorBlendAttachments: blendAttachments,
                DepthStencil: ((description.DepthCompare is { } compare)
                    ? new VkPipelineDepthStencilStateCreateInfo {
                        DepthCompareOp = ToVkCompareOp(compare: compare),
                        DepthTestEnable = True,
                        DepthWriteEnable = True,
                        SType = StructureTypePipelineDepthStencilStateCreateInfo,
                    }
                    : null),
                Device: logicalDevice.Commands,
                DynamicStates: [DynamicStateViewport, DynamicStateScissor],
                FragmentShaderModuleHandle: (fragmentShader?.Handle ?? 0),
                Multisample: new VkPipelineMultisampleStateCreateInfo {
                    RasterizationSamples = SampleCount1Bit,
                    SType = StructureTypePipelineMultisampleStateCreateInfo,
                    SampleShadingEnable = False,
                },
                PipelineCache: logicalDevice.PipelineCache,
                PipelineLayoutHandle: groups.PipelineLayoutHandle,
                Rasterization: new VkPipelineRasterizationStateCreateInfo {
                    CullMode = (description.Cull switch {
                        GpuCullMode.Back => CullModeBack,
                        GpuCullMode.Front => CullModeFront,
                        _ => CullModeNone,
                    }),
                    DepthBiasEnable = False,
                    DepthClampEnable = False,
                    // A triangle wound counter-clockwise as it appears on the attachment is a front face, the sense of the
                    // baked meshes' outward winding (SdfDualContouring). The recorder's negative-height viewport puts clip
                    // +y at the attachment's top, so the framebuffer-space sense matches the image; the D3D12 factory's
                    // FrontCounterClockwise = true is this setting's other side.
                    FrontFace = FrontFaceCounterClockwise,
                    LineWidth = 1f,
                    PolygonMode = PolygonModeFill,
                    RasterizerDiscardEnable = False,
                    SType = StructureTypePipelineRasterizationStateCreateInfo,
                },
                RenderPassHandle: pass.RenderPass.Handle,
                Topology: PrimitiveTopologyTriangleList,
                VertexAttributes: vertexAttributes,
                VertexBindings: ((vertexAttributes.Length == 0)
                    ? []
                    : [new VkVertexInputBindingDescription {
                        Binding = 0,
                        InputRate = VertexInputRateVertex,
                        Stride = vertexInput.StrideBytes,
                    }]),
                VertexShaderModuleHandle: vertexShader.Handle
            )
        );

        if (!result.IsSuccess()) {
            VulkanPipelineLayouts.Destroy(
                device: logicalDevice.Commands,
                layouts: groups
            );
        }

        result.ThrowIfFailed(device: logicalDevice.Commands, operation: "vkCreateGraphicsPipelines");

        if (0 == pipelineHandle) {
            throw new InvalidOperationException(message: "vkCreateGraphicsPipelines returned success without a valid graphics-pipeline handle.");
        }

        return new VulkanGraphicsPipeline(
            descriptorSetLayoutHandle: 0,
            device: logicalDevice.Commands,
            graphicsPipelineApi: graphicsPipelineApi,
            groupLayoutHandles: groups.SetLayoutHandles,
            layoutHandle: groups.PipelineLayoutHandle,
            pipelineHandle: pipelineHandle,
            setGroups: logicalDevice.SetGroups
        );
    }
    private static uint ToVkVertexFormat(GpuVertexFormat format) => format switch {
        GpuVertexFormat.R32G32Float => VulkanFormat.R32G32Sfloat,
        GpuVertexFormat.R32G32B32Float => VulkanFormat.R32G32B32Sfloat,
        GpuVertexFormat.R32G32B32A32Float => VulkanFormat.R32G32B32A32Sfloat,
        _ => throw new ArgumentOutOfRangeException(
            actualValue: format,
            message: "The vertex attribute format is not defined.",
            paramName: nameof(format)
        ),
    };
}
