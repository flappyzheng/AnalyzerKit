using System;
using Fantasy;

namespace AnalyzerKit.Fantasy
{
    /// <summary>
    /// 实体安全引用：在 Fantasy.EntityReference&lt;T&gt; 的基础上额外校验 IsDisposed。
    ///
    /// 原理：Fantasy.EntityReference&lt;T&gt; 是值类型，内部保存 <c>_entity</c> 和捕获时的
    /// <c>_runTimeId</c>（即 IEntity.PeerId；Fantasy 里 RuntimeId 就是 PeerId 的别名）。
    /// 读取 Value 时比较对象当前 PeerId 与捕获值，实体销毁后 PeerId 被清零（Entity.Dispose /
    /// Session.Dispose / Scene.DisposeCoreAsync 都会清零），因此 PeerId 不相等即失效；
    /// EntityReference 构造时也会拒绝已销毁对象。EntityRef 再补一次 IsDisposed 校验，覆盖
    /// 销毁流程中 IsDisposed 已为 true、PeerId 尚未清零的瞬时窗口。
    ///
    /// 用法：字段/集合里存 EntityRef&lt;T&gt;，使用时读 Value；不要直接存 Entity / Scene 引用。
    /// 注意：它不是弱引用，仍强引用目标对象；不跨线程提供同步语义，只防“误用已销毁/被复用对象”。
    /// </summary>
    public readonly struct EntityRef<T> where T : class, IEntity
    {
        private readonly EntityReference<T> _reference;

        private EntityRef(T? entity)
        {
            _reference = entity is null ? default : (EntityReference<T>)entity;
        }

        /// <summary>仍存活时返回实体，已销毁/被复用返回 null。</summary>
        public T? Value
        {
            get
            {
                var entity = _reference.Value;
                return entity is null || entity.IsDisposed ? null : entity;
            }
        }

        public bool IsValid => Value is not null;

        public static EntityRef<T> Capture(T? entity) => new(entity);

        public static implicit operator EntityRef<T>(T? entity) => new(entity);

        public static implicit operator T?(EntityRef<T> entityRef) => entityRef.Value;
    }
}
