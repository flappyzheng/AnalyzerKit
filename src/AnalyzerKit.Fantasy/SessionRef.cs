using Fantasy.Network;

namespace AnalyzerKit.Fantasy
{
    /// <summary>
    /// Session 安全引用：统一封装 IsDisposed 校验，避免异步回调里继续向已断开的连接发送消息。
    /// Session.Dispose 会先置 IsDisposed=true 再清零 PeerId，直接引用或 EntityReference 都可能
    /// 在销毁窗口内拿到对象，所以读取时统一判 IsDisposed 并返回 null。
    /// </summary>
    public readonly struct SessionRef
    {
        private readonly Session? _session;

        private SessionRef(Session? session)
        {
            _session = session;
        }

        public Session? Value
        {
            get
            {
                var session = _session;
                return session is null || session.IsDisposed ? null : session;
            }
        }

        public bool IsValid => Value is not null;

        public static SessionRef Capture(Session? session) => new(session);

        public static implicit operator SessionRef(Session? session) => new(session);

        public static implicit operator Session?(SessionRef sessionRef) => sessionRef.Value;
    }
}
