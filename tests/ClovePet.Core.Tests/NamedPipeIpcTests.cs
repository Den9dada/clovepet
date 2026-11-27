using ClovePet.Core.Geometry;
using ClovePet.Core.Ipc;
using Xunit;

namespace ClovePet.Core.Tests;

public sealed class NamedPipeIpcTests
{
    [Fact]
    public async Task SendWakeAsync_DeliversWakeCommandToRunningServer()
    {
        var pipeName = $"ClovePet.IPC.Test.{Guid.NewGuid():N}";
        var received = new TaskCompletionSource<IpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var server = new NamedPipeIpcServer(pipeName);
        server.MessageReceived += msg => received.TrySetResult(msg);
        server.Start();

        var client = new NamedPipeIpcClient(pipeName);
        var sent = await client.SendWakeAsync(TimeSpan.FromSeconds(2));

        Assert.True(sent);
        var message = await received.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(IpcCommandKind.Wake, message.Command);
        Assert.Null(message.SkillTrigger);
    }

    [Fact]
    public async Task SendSkillTriggerAsync_RoundTripsSkillIdFilePathsAndTriggerScreenPos()
    {
        var pipeName = $"ClovePet.IPC.Test.{Guid.NewGuid():N}";
        var received = new TaskCompletionSource<IpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var server = new NamedPipeIpcServer(pipeName);
        server.MessageReceived += msg => received.TrySetResult(msg);
        server.Start();

        var expectedPayload = new SkillTriggerPayload(
            SkillId: "file.delete",
            FilePaths: [@"C:\Users\Demo\Desktop\temp.txt", @"C:\Users\Demo\Desktop\old.log"],
            TriggerScreenPos: new IntPoint(640, 420));

        var client = new NamedPipeIpcClient(pipeName);
        var sent = await client.SendSkillTriggerAsync(expectedPayload, TimeSpan.FromSeconds(2));

        Assert.True(sent);
        var message = await received.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(IpcCommandKind.SkillTrigger, message.Command);
        Assert.NotNull(message.SkillTrigger);
        Assert.Equal("file.delete", message.SkillTrigger!.SkillId);
        Assert.Equal(expectedPayload.FilePaths, message.SkillTrigger.FilePaths);
        Assert.Equal(new IntPoint(640, 420), message.SkillTrigger.TriggerScreenPos);
    }

    [Fact]
    public async Task Server_HandlesMultipleSequentialClientMessages()
    {
        var pipeName = $"ClovePet.IPC.Test.{Guid.NewGuid():N}";
        var receivedMessages = new List<IpcMessage>();
        var allReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var server = new NamedPipeIpcServer(pipeName);
        server.MessageReceived += msg =>
        {
            lock (receivedMessages)
            {
                receivedMessages.Add(msg);
                if (receivedMessages.Count == 3)
                {
                    allReceived.TrySetResult();
                }
            }
        };
        server.Start();

        var client = new NamedPipeIpcClient(pipeName);
        Assert.True(await client.SendWakeAsync(TimeSpan.FromSeconds(2)));
        Assert.True(await client.SendSkillTriggerAsync(
            new SkillTriggerPayload("file.copy", [@"C:\a.txt"], new IntPoint(10, 20)),
            TimeSpan.FromSeconds(2)));
        Assert.True(await client.SendWakeAsync(TimeSpan.FromSeconds(2)));

        await allReceived.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(3, receivedMessages.Count);
        Assert.Equal(IpcCommandKind.Wake, receivedMessages[0].Command);
        Assert.Equal(IpcCommandKind.SkillTrigger, receivedMessages[1].Command);
        Assert.Equal(IpcCommandKind.Wake, receivedMessages[2].Command);
    }

    [Fact]
    public async Task SendWakeAsync_WhenNoServerIsListening_ReturnsFalseCleanly()
    {
        var pipeName = $"ClovePet.IPC.NoServer.{Guid.NewGuid():N}";
        var client = new NamedPipeIpcClient(pipeName);

        var sent = await client.SendWakeAsync(TimeSpan.FromMilliseconds(100));

        Assert.False(sent);
    }
}
