// Gorgon.
// Copyright (C) 2026 Michael Winsor
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.
//
// Created: October 8, 2026 3:28:56 PM
//
using System;
using System.Linq;
using Gorgon.Core;
using Gorgon.Graphics.Core.Properties;
using Gorgon.Math;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace Gorgon.Graphics.Core;

/// <summary>
/// Defines parameters for executing a list of dispatch commands stored in a GPU buffer.
/// </summary>
/// <remarks>
/// <para>
/// This is used by the <see cref="GorgonCommandList.Execute(GorgonComputeExecuteCall)"/> and <see cref="GorgonComputeCommandList.Execute(GorgonComputeExecuteCall)"/> methods, and is created with 
/// <see cref="CreateCpuRendering"/> or <see cref="CreateGpuRendering"/>.
/// </para>
/// <para>
/// An execute call reads its commands from a <see cref="GorgonExecuteBuffer"/>. Each command is a record that can set some of the execute constants, followed by the thread group counts for a dispatch. 
/// Executing the call is like recording a separate dispatch for every command, except that the thread group counts for each dispatch come from the buffer instead of from the application.
/// </para>
/// <para>
/// The commands can be written by the application on the CPU, or by a shader on the GPU. With GPU rendering, the shader also writes the number of commands to execute, so the GPU decides what is dispatched 
/// without the CPU reading any results back. The <see cref="Usage"/> property returns which kind of call this is. See <see cref="ExecuteUsage"/> for more information.
/// </para>
/// <para>
/// The pipeline state object, and the resources used by the compute shader on this object apply to every command in the call. To run a range of the commands with a different pipeline state object or 
/// different resources, change those values on this object, set the <see cref="CommandExecutionStartIndex"/> and <see cref="CommandExecutionCount"/> to the range, and execute the call again.
/// </para>
/// <para>
/// The execute constants are the only values that can change from one command to the next. To give each command more data, store a value in a execute constant that the shader uses to find that data, such as 
/// an index into a buffer, or the handle of a constant buffer view (see <see cref="GorgonConstantBufferView.GetViewHandle"/>). Data shared by every command can be written with 
/// <see cref="GorgonCommandList.WriteConstant{T}(int, in T)"/> before the call is executed.
/// </para>
/// <para>
/// Every command in the <see cref="Commands"/> buffer is a record of 32-bit values, laid out in this order:
/// <list type="number">
/// <item><description>The <see cref="ConstantCount"/> execute constant values, if any, in order starting at the <see cref="ConstantStart"/>.</description></item>
/// <item><description>The number of thread groups to dispatch in the X dimension (unsigned).</description></item>
/// <item><description>The number of thread groups to dispatch in the Y dimension (unsigned).</description></item>
/// <item><description>The number of thread groups to dispatch in the Z dimension (unsigned).</description></item>
/// <item><description>Optional application data, up to the <see cref="CommandSizeInBytes"/>. The GPU ignores these bytes.</description></item>
/// </list>
/// </para>
/// <para>
/// This makes the minimum size of a command 4 bytes for each execute constant, plus 12 bytes for the dispatch arguments. A command with a thread group count of 0 in any dimension dispatches nothing.
/// </para>
/// <para>
/// <note type="important">
/// <para>
/// Every command must contain all three thread group counts after its execute constants. The GPU reads the arguments for each dispatch from the command itself, so a command without them dispatches with 
/// whatever values are at that location in the buffer.
/// </para>
/// </note>
/// </para>
/// </remarks>
/// <example>
/// <para>
/// The following example creates commands that each set 1 execute constant (the index of a work item), followed by the thread group counts, and writes them on the CPU.
/// </para>
/// The C# code:
/// <code language="csharp">
/// <![CDATA[
/// // One command: 1 execute constant, then the dispatch arguments (16 bytes).
/// [StructLayout(LayoutKind.Sequential, Pack = 4)]
/// public struct DispatchCommand
/// {
///     public uint ItemIndex;         // Execute constant 0.
///     public uint ThreadGroupCountX; // The dispatch arguments must always follow the execute constants.
///     public uint ThreadGroupCountY;
///     public uint ThreadGroupCountZ;
/// }
///
/// DispatchCommand[] data = new DispatchCommand[itemCount];
///
/// for (int i = 0; i < data.Length; ++i)
/// {
///     data[i] = new DispatchCommand
///     {
///         ItemIndex = (uint)i,
///         ThreadGroupCountX = 4,
///         ThreadGroupCountY = 1,
///         ThreadGroupCountZ = 1
///     };
/// }
///
/// GorgonExecuteBuffer commands = new(graphics, "Commands", new GorgonExecuteBufferInfo(data.Length, Unsafe.SizeOf<DispatchCommand>()));
/// GorgonComputeExecuteCall executeCall = GorgonComputeExecuteCall.CreateCpuRendering(pso, commands, constantStart: 0, constantCount: 1);
///
/// computeCommandList.CopyRange<DispatchCommand>(data, commands);
/// computeCommandList.Execute(executeCall);
/// ]]>
/// </code>
/// The HLSL code that reads the execute constant:
/// <code>
/// <![CDATA[
/// cbuffer ExecuteConstants : register(b0, space1)
/// {
///     uint4 _constants;
/// };
///
/// // _constants.x holds the ItemIndex for the command being dispatched.
/// ]]>
/// </code>
/// </example>
/// <seealso cref="GorgonExecuteBuffer"/>
/// <seealso cref="ExecuteUsage"/>
/// <seealso cref="GorgonComputePso"/>
public sealed unsafe class GorgonComputeExecuteCall
        : GorgonComputeCallCommon, IDisposable
{
    private ComPtr<ID3D12CommandSignature> _d3dSignature;

    /// <summary>
    /// Property to return the underlying command signature for the call.
    /// </summary>
    internal ref readonly ComPtr<ID3D12CommandSignature> D3DCommandSignature => ref _d3dSignature;

    /// <inheritdoc cref="GorgonExecuteCallCommon.Graphics"/>
    public GorgonGraphics Graphics
    {
        get;
    }

    /// <inheritdoc cref="GorgonExecuteCallCommon.Usage"/>
    public ExecuteUsage Usage
    {
        get;
    }

    /// <summary>
    /// Property to set or return the buffer that holds the commands, and the counters, for this call.
    /// </summary>
    /// <exception cref="ArgumentException"><para>
    /// Thrown if the <see cref="GorgonExecuteBuffer.CommandSizeInBytes"/> of the buffer is not the same as the <see cref="CommandSizeInBytes"/> for this call.
    /// </para>
    /// <para>
    /// Thrown if the <see cref="Usage"/> is <see cref="ExecuteUsage.GpuRendering"/>, and the buffer has no counters.
    /// </para>
    /// </exception>
    /// <remarks>
    /// <para>
    /// Each command starts with the <see cref="ConstantCount"/> execute constant values, followed by the dispatch arguments, and the commands are <see cref="CommandSizeInBytes"/> bytes apart.
    /// </para>
    /// <para>
    /// When the <see cref="Usage"/> is <see cref="ExecuteUsage.CpuRendering"/>, the application writes the commands into the buffer before the call is executed.
    /// </para>
    /// <para>
    /// When the <see cref="Usage"/> is <see cref="ExecuteUsage.GpuRendering"/>, shaders write the commands and the counters through the views returned by 
    /// <see cref="GorgonExecuteBuffer.GetCommandsReadWriteView(int, int?)"/> and <see cref="GorgonExecuteBuffer.GetCountersReadWriteView(int, int?)"/>. The counters must be reset (e.g. with 
    /// <see cref="GorgonCommandList.ClearReadWriteView(GorgonRawBufferRwView, System.Runtime.Intrinsics.Vector128{int})"/>) before shaders increment them.
    /// </para>
    /// <para>
    /// A different buffer can be assigned between executions, as long as its commands are the same size.
    /// </para>
    /// <para type="no_assign">
    /// <note type="warning">
    /// <para>
    /// Do not pass this buffer to <see cref="GorgonComputeCallCommon.AssignBuffers(ReadOnlySpan{GorgonUsedBuffer})"/> on this call. The execute call manages the buffer's state itself.
    /// </para>
    /// </note>
    /// </para>
    /// </remarks>
    public GorgonExecuteBuffer Commands
    {
        get;
        set
        {
            if (value.CommandSizeInBytes != CommandSizeInBytes)
            {
                throw new ArgumentException(string.Format(Resources.GORGFX_ERR_EXECUTE_COMMAND_SIZE_MISMATCH, value.Name, value.CommandSizeInBytes, CommandSizeInBytes), nameof(value));
            }

            if ((Usage == ExecuteUsage.GpuRendering) && (value.CounterCount < 1))
            {
                throw new ArgumentException(string.Format(Resources.GORGFX_ERR_EXECUTE_GPU_NEEDS_COUNTERS, value.Name), nameof(value));
            }

            field = value;
        }
    }

    /// <summary>
    /// Property to return the number of counters in the <see cref="Commands"/> buffer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is only used when the <see cref="Usage"/> is <see cref="ExecuteUsage.GpuRendering"/>, and is 0 otherwise. Each counter holds the number of commands to execute for one execution of the call. 
    /// Multiple counters let shaders count the commands for different ranges of the buffer separately (for example, one range for each pipeline state object), and the counter used by an execution is selected 
    /// with the <see cref="CounterIndex"/>.
    /// </para>
    /// </remarks>
    public int CounterCount => Usage == ExecuteUsage.GpuRendering ? Commands.CounterCount : 0;

    /// <summary>
    /// Property to return the index of the first execute constant that each command sets.
    /// </summary>
    /// <remarks>
    /// <para type="constants">
    /// The execute constants are numbered from 0 to 7. Constants 0 to 3 are the four 32-bit values of <c>register(b0, space1)</c>, and constants 4 to 7 are the four 32-bit values of 
    /// <c>register(b1, space1)</c>. Each command sets the <see cref="ConstantCount"/> constants starting at the <see cref="ConstantStart"/>, and the range can cross from one register to the next.
    /// </para>
    /// <para type="constants">
    /// In a shader, each register is a constant buffer of 4 unsigned integers, for example: <c>cbuffer ExecuteConstants : register(b0, space1) { uint4 values; };</c>.
    /// </para>
    /// <para type="constants">
    /// The values for the constants are stored at the start of each command, in order, as 32-bit values. Once the call is executed, the execute constants set by the commands are reset to 0.
    /// </para>
    /// <para>
    /// This value is the index of a execute constant, not an offset in bytes.
    /// </para>
    /// </remarks>
    public int ConstantStart
    {
        get;
    }

    /// <summary>
    /// Property to return the number of execute constants that each command sets.
    /// </summary>
    /// <remarks>
    /// <inheritdoc cref="ConstantStart" path="/remarks/para[@type='constants']"/>
    /// <para>
    /// If this value is 0, the commands do not set any execute constants.
    /// </para>
    /// </remarks>
    public int ConstantCount
    {
        get;
    }

    /// <summary>
    /// Property to set or return the index of the first command to execute.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This value is the index of a command in the <see cref="Commands"/> buffer, not an offset in bytes. The commands from this index, up to the <see cref="CommandExecutionCount"/>, must be in the buffer.
    /// </para>
    /// <para>
    /// The default value is 0.
    /// </para>
    /// </remarks>
    public int CommandExecutionStartIndex
    {
        get;
        set;
    }

    /// <summary>
    /// Property to set or return the maximum number of commands to execute.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When the <see cref="Usage"/> is <see cref="ExecuteUsage.CpuRendering"/>, this is the number of commands executed. When the <see cref="Usage"/> is <see cref="ExecuteUsage.GpuRendering"/>, this is the 
    /// maximum number of commands executed, and the counter selected by the <see cref="CounterIndex"/> decides how many are executed.
    /// </para>
    /// <para>
    /// The default value is the <see cref="CommandCount"/> of the <see cref="Commands"/> buffer the call was created with.
    /// </para>
    /// </remarks>
    public int CommandExecutionCount
    {
        get;
        set;
    }

    /// <summary>
    /// Property to return the total number of commands the <see cref="Commands"/> buffer can hold.
    /// </summary>
    public int CommandCount => Commands.CommandCount;

    /// <summary>
    /// Property to return the distance, in bytes, between the start of one command and the start of the next in the execution call.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the <see cref="GorgonExecuteBuffer.CommandSizeInBytes"/> of the <see cref="Commands"/> buffer the call was created with. Any buffer assigned to the <see cref="Commands"/> property must use the 
    /// same size.
    /// </para>
    /// </remarks>
    public int CommandSizeInBytes
    {
        get;
    }

    /// <summary>
    /// Property to set or return the index of the counter that holds the number of commands to execute.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is only used when the <see cref="Usage"/> is <see cref="ExecuteUsage.GpuRendering"/>. This value is the index of a counter in the <see cref="Commands"/> buffer, not an offset in bytes. The number 
    /// of commands executed is the lesser of the value in this counter and the <see cref="CommandExecutionCount"/>, which lets a shader on the GPU decide how many commands are executed.
    /// </para>
    /// <para>
    /// The default value is 0.
    /// </para>
    /// </remarks>
    public int CounterIndex
    {
        get;
        set;
    }

    /// <inheritdoc cref="GorgonGraphicsFactory.Dispose(bool)"/>
    private void Dispose(bool disposing)
    {
        if (disposing)
        {
            this.UnregisterDisposable(Graphics);
        }

        _d3dSignature.Dispose();
    }

    /// <summary>
    /// Function to create the command signature for this call.
    /// </summary>
    /// <returns>The command signature.</returns>
    private ComPtr<ID3D12CommandSignature> CreateNative()
    {
        D3D12_INDIRECT_ARGUMENT_DESC* args = stackalloc D3D12_INDIRECT_ARGUMENT_DESC[3];
        int argCount = GetConstantArguments(args);

        args[argCount++] = new D3D12_INDIRECT_ARGUMENT_DESC
        {
            Type = D3D12_INDIRECT_ARGUMENT_TYPE.D3D12_INDIRECT_ARGUMENT_TYPE_DISPATCH
        };

        D3D12_COMMAND_SIGNATURE_DESC sigDesc = new()
        {
            ByteStride = (uint)CommandSizeInBytes,
            NumArgumentDescs = (uint)argCount,
            pArgumentDescs = args
        };

        // D3D12 rejects a root signature when the commands do not change any root arguments, and requires one when they do.
        ID3D12RootSignature* rootSignature = ConstantCount > 0 ? Graphics.D3DRootSignature.Get() : null;
        ComPtr<ID3D12CommandSignature> result = default;

        Graphics.D3DDevice.Get()->CreateCommandSignature(&sigDesc, rootSignature, Win32.__uuidof<ID3D12CommandSignature>(), (void**)result.GetAddressOf())
            .ThrowIfFailed(GorgonResult.CannotCreate, Resources.GORGFX_ERR_CANNOT_CREATE_EXECUTION_CALL);

        return result;
    }

    /// <summary>
    /// Function to create a description for an argument that sets execute constants from a command.
    /// </summary>
    /// <param name="group">The group of execute constants to set: 0 for <c>register(b0, space1)</c>, or 1 for <c>register(b1, space1)</c>.</param>
    /// <param name="offset">The index of the first value to set within the group.</param>
    /// <param name="count">The number of values to set.</param>
    /// <returns>The description for the argument.</returns>
    private static D3D12_INDIRECT_ARGUMENT_DESC CreateConstantArgument(int group, int offset, int count)
    {
        D3D12_INDIRECT_ARGUMENT_DESC result = new()
        {
            Type = D3D12_INDIRECT_ARGUMENT_TYPE.D3D12_INDIRECT_ARGUMENT_TYPE_CONSTANT
        };

        result.Constant.RootParameterIndex = (uint)(GorgonGraphics.MaxRootCbvCount + group);
        result.Constant.DestOffsetIn32BitValues = (uint)offset;
        result.Constant.Num32BitValuesToSet = (uint)count;

        return result;
    }

    /// <summary>
    /// Function to write the descriptions for the arguments that set the execute constants from a command.
    /// </summary>
    /// <param name="arguments">The arguments to write into. This must have room for at least 2 arguments.</param>
    /// <returns>The number of arguments written: 0 if no constants are set, 1 if the constants are in one register, or 2 if they cross into the second register.</returns>
    private int GetConstantArguments(D3D12_INDIRECT_ARGUMENT_DESC* arguments)
    {
        if (ConstantCount < 1)
        {
            return 0;
        }

        const int groupSize = GorgonGraphics.MaxExecuteConstantCount / 2;
        int group = ConstantStart / groupSize;
        int offset = ConstantStart % groupSize;
        int firstCount = ConstantCount.Min(groupSize - offset);

        arguments[0] = CreateConstantArgument(group, offset, firstCount);

        if (firstCount == ConstantCount)
        {
            return 1;
        }

        arguments[1] = CreateConstantArgument(group + 1, 0, ConstantCount - firstCount);

        return 2;
    }

    /// <summary>
    /// Function to validate the values used to create an execute call.
    /// </summary>
    /// <param name="usage">How the commands for the call are written.</param>
    /// <param name="constantStart">The index of the first execute constant that each command sets.</param>
    /// <param name="constantCount">The number of execute constants that each command sets.</param>
    /// <param name="commands">The buffer that holds the commands.</param>
    /// <param name="minimumCommandSize">The minimum size, in bytes, of a command for the call.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if either constant value is less than 0, or the range goes past the last execute constant.</exception>
    /// <exception cref="ArgumentException">Thrown if the commands in the <paramref name="commands"/> buffer are smaller than the <paramref name="minimumCommandSize"/>, or the buffer has no counters for GPU rendering.</exception>
    private static void Validate(ExecuteUsage usage, int constantStart, int constantCount, GorgonExecuteBuffer commands, int minimumCommandSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(constantStart);
        ArgumentOutOfRangeException.ThrowIfNegative(constantCount);

        if ((constantStart + constantCount) > GorgonGraphics.MaxExecuteConstantCount)
        {
            throw new ArgumentOutOfRangeException(nameof(constantCount), string.Format(Resources.GORGFX_ERR_EXECUTE_CONSTANT_RANGE_INVALID, constantStart, constantCount, GorgonGraphics.MaxExecuteConstantCount));
        }

        if (commands.CommandSizeInBytes < minimumCommandSize)
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_EXECUTE_COMMAND_SIZE_TOO_SMALL, commands.Name, commands.CommandSizeInBytes, minimumCommandSize), nameof(commands));
        }

        if ((usage == ExecuteUsage.GpuRendering) && (commands.CounterCount < 1))
        {
            throw new ArgumentException(string.Format(Resources.GORGFX_ERR_EXECUTE_GPU_NEEDS_COUNTERS, commands.Name), nameof(commands));
        }
    }

    /// <summary>
    /// Function to calculate the minimum size, in bytes, of a single command for this call.
    /// </summary>
    /// <param name="constantCount">The number of execute constants that each command sets.</param>
    /// <returns>The minimum size of a command, in bytes.</returns>
    private static int CalculateCommandSize(int constantCount) => (constantCount * sizeof(uint)) + sizeof(D3D12_DISPATCH_ARGUMENTS);

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Function to create an execute call whose commands are written by the application on the CPU.
    /// </summary>
    /// <param name="pso">The compute pipeline state object to use for every command in the call.</param>
    /// <param name="commands">The buffer that holds the commands.</param>
    /// <param name="constantStart">[Optional] The index (not the byte offset) of the first execute constant that each command sets.</param>
    /// <param name="constantCount">[Optional] The number of execute constants that each command sets.</param>
    /// <returns>A new <see cref="GorgonComputeExecuteCall"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><para>
    /// Thrown if the <paramref name="constantStart"/> or the <paramref name="constantCount"/> is less than 0.
    /// </para>
    /// <para>
    /// Thrown if the <paramref name="constantStart"/> plus the <paramref name="constantCount"/> is greater than <see cref="GorgonGraphics.MaxExecuteConstantCount"/>.
    /// </para>
    /// </exception>
    /// <exception cref="ArgumentException">Thrown if the commands in the <paramref name="commands"/> buffer are smaller than the minimum size of a command for the call.</exception>
    /// <exception cref="GorgonException">Thrown if the command signature for the call could not be created.</exception>
    /// <remarks>
    /// <para type="cpu">
    /// The application writes the commands into the <paramref name="commands"/> buffer, and the <see cref="CommandExecutionCount"/> decides how many are executed.
    /// </para>
    /// <para type="command_size">
    /// The <see cref="GorgonExecuteBuffer.CommandSizeInBytes"/> of the <paramref name="commands"/> buffer must be at least the minimum size of a command for the call: 4 bytes for each execute constant, plus 
    /// 12 bytes for the dispatch arguments.
    /// </para>
    /// <para type="constants">
    /// See <see cref="ConstantStart"/> for how the execute constants are declared in shaders.
    /// </para>
    /// </remarks>
    public static GorgonComputeExecuteCall CreateCpuRendering(GorgonComputePso pso, GorgonExecuteBuffer commands, int constantStart = 0, int constantCount = 0)
    {
        Validate(ExecuteUsage.CpuRendering, constantStart, constantCount, commands, CalculateCommandSize(constantCount));

        return new GorgonComputeExecuteCall(pso, ExecuteUsage.CpuRendering, constantStart, constantCount, commands);
    }

    /// <summary>
    /// Function to create an execute call whose commands, and the number of commands to execute, are written by shaders on the GPU.
    /// </summary>
    /// <param name="pso"><inheritdoc cref="CreateCpuRendering" path="/param[@name='pso']"/></param>
    /// <param name="commands">The buffer that holds the commands, and the counters for the number of commands to execute.</param>
    /// <param name="constantStart"><inheritdoc cref="CreateCpuRendering" path="/param[@name='constantStart']"/></param>
    /// <param name="constantCount"><inheritdoc cref="CreateCpuRendering" path="/param[@name='constantCount']"/></param>
    /// <inheritdoc cref="CreateCpuRendering" path="/returns"/>
    /// <exception cref="ArgumentOutOfRangeException"><para>
    /// Thrown if the <paramref name="constantStart"/> or the <paramref name="constantCount"/> is less than 0.
    /// </para>
    /// <para>
    /// Thrown if the <paramref name="constantStart"/> plus the <paramref name="constantCount"/> is greater than <see cref="GorgonGraphics.MaxExecuteConstantCount"/>.
    /// </para>
    /// </exception>
    /// <exception cref="ArgumentException"><para>
    /// Thrown if the commands in the <paramref name="commands"/> buffer are smaller than the minimum size of a command for the call.
    /// </para>
    /// <para>
    /// Thrown if the <paramref name="commands"/> buffer has no counters.
    /// </para>
    /// </exception>
    /// <inheritdoc cref="CreateCpuRendering" path="/exception[@cref='T:Gorgon.Core.GorgonException']"/>
    /// <remarks>
    /// <para type="gpu">
    /// A shader writes the commands, and counts the commands it writes, into the <paramref name="commands"/> buffer through the views returned by 
    /// <see cref="GorgonExecuteBuffer.GetCommandsReadWriteView(int, int?)"/> and <see cref="GorgonExecuteBuffer.GetCountersReadWriteView(int, int?)"/>. The buffer must be created with at least 1 counter, and 
    /// with the <see cref="GorgonCommonBufferInfo.HasReadWriteAccess"/> property set to <b>true</b>.
    /// </para>
    /// <para type="gpu">
    /// When the call is executed, the number of commands executed is the lesser of the <see cref="CommandExecutionCount"/> and the value of the counter selected by the <see cref="CounterIndex"/>. The 
    /// counters must be reset (e.g. with <see cref="GorgonCommandList.ClearReadWriteView(GorgonRawBufferRwView, System.Runtime.Intrinsics.Vector128{int})"/>) before the shader increments them.
    /// </para>
    /// <inheritdoc cref="CreateCpuRendering" path="/remarks/para[@type='command_size']"/>
    /// <inheritdoc cref="CreateCpuRendering" path="/remarks/para[@type='constants']"/>
    /// </remarks>
    public static GorgonComputeExecuteCall CreateGpuRendering(GorgonComputePso pso, GorgonExecuteBuffer commands, int constantStart = 0, int constantCount = 0)
    {
        Validate(ExecuteUsage.GpuRendering, constantStart, constantCount, commands, CalculateCommandSize(constantCount));

        return new GorgonComputeExecuteCall(pso, ExecuteUsage.GpuRendering, constantStart, constantCount, commands);
    }

    /// <summary>
    /// Finalizer.
    /// </summary>
    ~GorgonComputeExecuteCall() => Dispose(false);

    /// <summary>
    /// Initializes a new instance of the <see cref="GorgonComputeExecuteCall"/> class.
    /// </summary>
    /// <param name="pso">The compute pipeline state object to use for every command in the call.</param>
    /// <param name="usage">How the commands for the call are written.</param>
    /// <param name="constantStart">The index of the first execute constant that each command sets.</param>
    /// <param name="constantCount">The number of execute constants that each command sets.</param>
    /// <param name="commands">The buffer that holds the commands.</param>
    private GorgonComputeExecuteCall(GorgonComputePso pso, ExecuteUsage usage, int constantStart, int constantCount, GorgonExecuteBuffer commands)
        : base(pso)
    {
        Graphics = pso.Graphics;
        Usage = usage;
        ConstantStart = constantStart;
        ConstantCount = constantCount;
        CommandSizeInBytes = commands.CommandSizeInBytes;
        Commands = commands;
        CommandExecutionCount = CommandCount;

        _d3dSignature = CreateNative();

        this.RegisterDisposable(Graphics);
    }
}
