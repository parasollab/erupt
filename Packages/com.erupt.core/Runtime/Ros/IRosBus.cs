using System;
using Unity.Robotics.ROSTCPConnector;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;

namespace Erupt.Ros
{
    /// <summary>
    /// The ROS transport, behind a seam. Exists so scenes can run headless in tests
    /// without a live TCP endpoint.
    /// </summary>
    /// <remarks>
    /// Mirrors the subset of ROSConnection that ERUPT actually uses. RegisterPublisher
    /// returns void because no call site uses ROSConnection's RosTopicState return.
    /// This is transport only: no topic, service or message type is renamed by it.
    /// </remarks>
    public interface IRosBus
    {
        bool HasConnectionThread { get; }

        /// <summary>
        /// True while the connector is in its error/backoff state (no endpoint reachable).
        /// </summary>
        bool HasConnectionError { get; }

        /// <summary>
        /// The ROS 2 distribution of the host this bus last connected to, as its endpoint
        /// reports it, in lower case ("jazzy", "lyrical"). Empty until an endpoint has said,
        /// and for an endpoint that does not say (one from before the Lyrical release, which
        /// runs Jazzy). A message whose layout differs between distributions is sent in the
        /// form this names; see the MoveIt plugin's <c>MoveItWire</c>.
        /// </summary>
        string HostRosDistro { get; }

        void Subscribe<T>(string topic, Action<T> callback) where T : Message;

        void Unsubscribe<T>(string topic, Action<T> callback) where T : Message;

        void RegisterPublisher<T>(string topic) where T : Message;

        /// <summary>
        /// Registers with an explicit outgoing queue size. The connector keeps the first
        /// registration's size for a topic, so every registrant of a shared topic must pass
        /// the same value.
        /// </summary>
        void RegisterPublisher<T>(string topic, int queueSize) where T : Message;

        void RegisterRosService<TRequest, TResponse>(string serviceName)
            where TRequest : Message where TResponse : Message;

        void SendServiceMessage<TResponse>(string serviceName, Message request, Action<TResponse> callback)
            where TResponse : Message, new();

        IRosActionClient<TGoal, TResult, TFeedback>
            RegisterActionClient<TGoal, TResult, TFeedback>(string actionName)
            where TGoal : Message where TResult : Message where TFeedback : Message;

        void Publish(string topic, Message message);

        void Publish(string topic, Message message, bool useTrailingPad);
    }
}
