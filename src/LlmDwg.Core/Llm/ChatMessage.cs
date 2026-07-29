using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace LlmDwg.Core.Llm
{
    /// <summary>One turn of a chat completion request.</summary>
    public sealed class ChatMessage
    {
        public const string SystemRole = "system";
        public const string UserRole = "user";
        public const string AssistantRole = "assistant";

        public ChatMessage(string role, string content)
        {
            Role = role;
            Content = content;
        }

        public string Role { get; }

        public string Content { get; }

        public static ChatMessage System(string content) => new ChatMessage(SystemRole, content);

        public static ChatMessage User(string content) => new ChatMessage(UserRole, content);

        public static ChatMessage Assistant(string content) => new ChatMessage(AssistantRole, content);

        public override string ToString() => Role + ": " + Content;
    }

    /// <summary>
    /// A chat completion provider.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Deliberately the whole surface: messages in, text out. Everything that
    /// makes this project work — the grammar prompt, the router, the
    /// generate-verify-repair loop — sits above this line in
    /// <c>LlmDwg.Core</c>, where it is exercised by a fake client without a
    /// network, an API key, or AutoCAD.
    /// </para>
    /// <para>
    /// It is also the seam for letting the user pick a model later. The first
    /// implementation talks to OpenRouter, which is itself a multi-provider
    /// front end, so swapping models is a string change and swapping providers
    /// is one more class.
    /// </para>
    /// </remarks>
    public interface IChatClient
    {
        /// <summary>Identifier of the model that will answer — for logs and UI.</summary>
        string ModelId { get; }

        /// <summary>
        /// Send a conversation and return the assistant's reply text.
        /// </summary>
        /// <exception cref="ChatException">
        /// The provider refused, failed, or returned nothing usable.
        /// </exception>
        Task<string> CompleteAsync(
            IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken);
    }

    /// <summary>A chat request that did not produce usable text.</summary>
    public sealed class ChatException : Exception
    {
        public ChatException(string message) : base(message)
        {
        }

        public ChatException(string message, Exception inner) : base(message, inner)
        {
        }
    }
}
