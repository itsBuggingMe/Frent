using Frent.Collections;
using Frent.Components;
using Frent.Core;
using Frent.Core.Archetypes;
using Frent.Core.Events;
using Frent.Systems;
using Frent.Systems.Queries;
using Frent.Updating;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Frent.Tests")]
namespace Frent;

/*
 * Sparse set todo:
 * [x] Track sparse set index
 * [x] Bitset table for sparse set component set (limit to 256 sparse components?)
 * [x] Get/Set/Has/ + other non mutating methods
 * [x] Add/Remove
 * [x] Updates
 * [ ] Systems
 * [x] Deferred Updates
 * [x] Benchmarks
 * [x] Fuzzer project
 * [x] Tests for lifetime for sparse + archetypical & for all apis, create, create many, add, remove, tag, detach, delete, world dispose +
 */

/// <summary>
/// A collection of entities that can be updated and queried. Is not thread safe.
/// </summary>
public partial class World : IDisposable
{
    #region Static Version Management
    private static int _nextWorldID = 1;
    #endregion

    //entity ID -> entity metadata
    internal Table<EntityLocation> EntityTable = new Table<EntityLocation>(256);

    //archetype ID -> Archetype
    internal WorldArchetypeTableItem[] WorldArchetypeTable;
    internal ComponentSparseSetBase[] WorldSparseSetTable;
    // linkID -> link table entry
    internal LinkTable[] WorldLinkTable = [];
    internal FastStack<LinkID>[] AssociatedLinks = [];

    internal struct WorldArchetypeTableItem(Archetype archetype, Archetype temp)
    {
        public Archetype Archetype = archetype;
        public Archetype DeferredCreationArchetype = temp;
    }

    internal RefDictionary<ArchetypeEdgeKey, Archetype> ArchetypeGraphEdges = new();

    /// <summary>
    /// Points to the first element in the linked list of <see cref="EntityTable"/>.
    /// </summary>
    /// <remarks>This is similar to how <see href="https://source.dot.net/#System.Private.CoreLib/src/libraries/System.Private.CoreLib/src/System/Collections/Generic/Dictionary.cs,32">Dictionary[TKey, TValue]</see> implements it.</remarks>
    private int _freelist = -1;

    private int _freeListCount;

    private RefDictionary<Type, UpdateFilter> _updatesByAttributes = new();
    private RefDictionary<ComponentID, SingleComponentUpdateFilter> _singleComponentUpdates = new();
    internal int NextEntityID;

    internal readonly ushort WorldID;
    internal readonly Entity DefaultWorldEntity;
    private bool _isDisposed = false;

    internal volatile bool _worldUpdateMethodCalled;

    internal void EnterWorldUpdateMethod()
    {
        if (_worldUpdateMethodCalled)
            FrentExceptions.Throw_InvalidOperationException("Nested World.Update calls are not supported!");
        _worldUpdateMethodCalled = true;
    }

    internal void ExitWorldUpdateMethod()
    {
        _worldUpdateMethodCalled = false;
    }

    internal FastStack<QueryImpl> QueryCache = new FastStack<QueryImpl>(4);
    private Action<ushort>? _queryDisposeCallbacks;
    internal CountdownEvent SharedCountdown => _sharedCountdown;
    private CountdownEvent _sharedCountdown = new(0);
    internal FastStack<ArchetypeID> EnabledArchetypes = FastStack<ArchetypeID>.Create(16);

    // -1: normal state
    // 0: some kind of transition in End/Enter
    // n: n systems/updates active
    private int _allowStructuralChanges = -1;

    internal CommandBuffer WorldUpdateCommandBuffer;

    internal EntityOnlyEvent EntityCreatedEvent = new EntityOnlyEvent();
    internal EntityOnlyEvent EntityDeletedEvent = new EntityOnlyEvent();
    internal Event<ComponentID> ComponentAddedEvent = new Event<ComponentID>();
    internal Event<ComponentID> ComponentRemovedEvent = new Event<ComponentID>();
    internal TagEvent Tagged = new TagEvent();
    internal TagEvent Untagged = new TagEvent();
    internal LinkEvent IncomingLinkedEvent = new LinkEvent();
    internal LinkEvent OutgoingLinkedEvent = new LinkEvent();
    internal LinkEvent IncomingUnlinkedEvent = new LinkEvent();
    internal LinkEvent OutgoingUnlinkedEvent = new LinkEvent();

    //these lookups exists for programmical api optimization
    //normal <T1, T2...> methods use a shared global static cache
    internal FastLookup AddComponentLookup = new();
    internal FastLookup RemoveComponentLookup = new();
    internal FastLookup AddTagLookup = new();
    internal FastLookup RemoveTagLookup = new();


    internal EntityFlags WorldEventFlags;

    internal FastStack<ArchetypeDeferredUpdateRecord> DeferredCreationArchetypes = FastStack<ArchetypeDeferredUpdateRecord>.Create(4);
    private FastStack<ArchetypeDeferredUpdateRecord> _altDeferredCreationArchetypes = FastStack<ArchetypeDeferredUpdateRecord>.Create(4);

    internal FastStack<int> DeferredCreationEntities = FastStack<int>.Create(4);
    private FastStack<int> _altDeferredCreationEntities = FastStack<int>.Create(4);

    /// <summary>
    /// The current uniform provider used when updating components/queries with uniforms.
    /// </summary>
    public IUniformProvider UniformProvider
    {
        get => _uniformProvider;
        set => _uniformProvider = value ?? NullUniformProvider.Instance;
    }
    private IUniformProvider _uniformProvider;

    /// <summary>
    /// When <see langword="true"/>, entities created during <see cref="World.Update()"/>, <see cref="World.Update(Type)"/>, <see cref="World.Update{T}()"/>, and <see cref="World.UpdateComponent(ComponentID)"/> will also be updated during the same update.
    /// </summary>
    public bool UpdateDeferredCreationEntities { get; set; }

    /// <summary>
    /// Gets the current number of entities managed by the world.
    /// </summary>
    public int EntityCount => NextEntityID - _freeListCount;

    internal RefDictionary<EntityIDOnly, EventRecord> EventLookup = new();
    internal readonly Archetype DefaultArchetype;

    /// <summary>
    /// Invoked whenever an entity is created on this world.
    /// </summary>
    public event Action<Entity> EntityCreated
    {
        add
        {
            EntityCreatedEvent.Add(value);
            WorldEventFlags |= EntityFlags.WorldCreate;
        }
        remove
        {
            EntityCreatedEvent.Remove(value);
            if (!EntityCreatedEvent.HasListeners)
                WorldEventFlags &= ~EntityFlags.WorldCreate;
        }
    }
    /// <summary>
    /// Invoked whenever an entity belonging to this world is deleted.
    /// </summary>
    public event Action<Entity> EntityDeleted
    {
        add
        {
            EntityDeletedEvent.Add(value);
            WorldEventFlags |= EntityFlags.OnDelete;
        }
        remove
        {
            EntityDeletedEvent.Remove(value);
            if (!EntityDeletedEvent.HasListeners)
                WorldEventFlags &= ~EntityFlags.OnDelete;
        }
    }

    /// <summary>
    /// Invoked whenever a component is added to an entity.
    /// </summary>
    public event Action<Entity, ComponentID> ComponentAdded
    {
        add => AddEvent(ref ComponentAddedEvent, value, EntityFlags.AddComp);
        remove => RemoveEvent(ref ComponentAddedEvent, value, EntityFlags.AddComp);
    }

    /// <summary>
    /// Invoked whenever a component is removed from an entity.
    /// </summary>
    public event Action<Entity, ComponentID> ComponentRemoved
    {
        add => AddEvent(ref ComponentRemovedEvent, value, EntityFlags.RemoveComp);
        remove => RemoveEvent(ref ComponentRemovedEvent, value, EntityFlags.RemoveComp);
    }

    /// <summary>
    /// Invoked whenever a tag is added to an entity.
    /// </summary>
    public event Action<Entity, TagID> TagTagged
    {
        add => AddEvent(ref Tagged, value, EntityFlags.Tagged);
        remove => RemoveEvent(ref Tagged, value, EntityFlags.Tagged);
    }

    /// <summary>
    /// Invoked whenever a tag is removed from an entity.
    /// </summary>
    public event Action<Entity, TagID> TagUntagged
    {
        add => AddEvent(ref Untagged, value, EntityFlags.Untagged);
        remove => RemoveEvent(ref Untagged, value, EntityFlags.Untagged);
    }

    /// <summary>
    /// Invoked whenever a tag is removed from an entity.
    /// </summary>
    [Obsolete("Event is renamed to TagUntagged.", false)]
    public event Action<Entity, TagID> TagDetached
    {
        add => AddEvent(ref Untagged, value, EntityFlags.Untagged);
        remove => RemoveEvent(ref Untagged, value, EntityFlags.Untagged);
    }

    /// <summary>
    /// Invoked whenever an entity becomes the target of a link.
    /// </summary>
    public event Action<Entity, LinkID> IncomingLinked
    {
        add => AddEvent(ref IncomingLinkedEvent, value, EntityFlags.OnIncomingLinked);
        remove => RemoveEvent(ref IncomingLinkedEvent, value, EntityFlags.OnIncomingLinked);
    }

    /// <summary>
    /// Invoked whenever an entity becomes the source of a link.
    /// </summary>
    public event Action<Entity, LinkID> OutgoingLinked
    {
        add => AddEvent(ref OutgoingLinkedEvent, value, EntityFlags.OnOutgoingLinked);
        remove => RemoveEvent(ref OutgoingLinkedEvent, value, EntityFlags.OnOutgoingLinked);
    }

    /// <summary>
    /// Invoked whenever an incoming link is removed from an entity.
    /// </summary>
    public event Action<Entity, LinkID> IncomingUnlinked
    {
        add => AddEvent(ref IncomingUnlinkedEvent, value, EntityFlags.OnIncomingUnlinked);
        remove => RemoveEvent(ref IncomingUnlinkedEvent, value, EntityFlags.OnIncomingUnlinked);
    }

    /// <summary>
    /// Invoked whenever an outgoing link is removed from an entity.
    /// </summary>
    public event Action<Entity, LinkID> OutgoingUnlinked
    {
        add => AddEvent(ref OutgoingUnlinkedEvent, value, EntityFlags.OnOutgoingUnlinked);
        remove => RemoveEvent(ref OutgoingUnlinkedEvent, value, EntityFlags.OnOutgoingUnlinked);
    }

    private void AddEvent<T>(ref Event<T> @event, Action<Entity, T> action, EntityFlags flag)
    {
        @event.Add(action);
        WorldEventFlags |= flag;
    }

    private void RemoveEvent<T>(ref Event<T> @event, Action<Entity, T> action, EntityFlags flag)
    {
        @event.Remove(action);
        if (!@event.HasListeners)
            WorldEventFlags &= ~flag;
    }

    /// <summary>
    /// Creates a world with zero entities and a uniform provider.
    /// </summary>
    /// <param name="uniformProvider">The initial uniform provider to be used.</param>
    /// <param name="updateDeferredCreationEntities">When <see langword="true"/>, entities created during <see cref="World.Update()"/>, <see cref="World.Update(Type)"/>, and <see cref="World.Update{T}()"/> will also be updated during the same update.</param>
    public World(IUniformProvider? uniformProvider = null, bool updateDeferredCreationEntities = false)
    {
        _uniformProvider = uniformProvider ?? NullUniformProvider.Instance;
        UpdateDeferredCreationEntities = updateDeferredCreationEntities;
        WorldID = (ushort)Interlocked.Increment(ref _nextWorldID);

        GlobalWorldTables.Worlds[WorldID] = this;

        WorldArchetypeTable = new WorldArchetypeTableItem[GlobalWorldTables.ComponentTagLocationTable.Length];
        WorldSparseSetTable = new ComponentSparseSetBase[Component.ComponentTableBySparseIndex.Count];
        GrowLinkTable(Link.LinkTableBufferSize);

        for (int i = 1; i < WorldSparseSetTable.Length; i++)
            WorldSparseSetTable[i] = Component.ComponentTableBySparseIndex[i].Factory.CreateSparseSet();

        DefaultWorldEntity = new Entity(WorldID, default, default);

        WorldUpdateCommandBuffer = new CommandBuffer(this);
        DefaultArchetype = Archetype.CreateOrGetExistingArchetype([], [], this, ImmutableArray<ComponentID>.Empty, ImmutableArray<TagID>.Empty);
    }

    internal Entity CreateEntityFromLocation(EntityLocation entityLocation)
    {
        ref EntityLocation slot = ref FindNewEntityLocation(out int entityId);
        slot.Archetype = entityLocation.Archetype;
        slot.Index = entityLocation.Index;
        slot.Flags = entityLocation.Flags;

        entityLocation.Archetype.ClearBitset(entityLocation.Index);

        return new Entity(WorldID, slot.Version, entityId);
    }

    /// <summary>
    /// Copies the entity at <paramref name="sourceLocation"/> from <paramref name="sourceWorld"/> into this world.
    /// </summary>
    internal Entity CopyEntityFrom(World sourceWorld, EntityLocation sourceLocation, int sourceEntityId, bool callIniters, bool callEvents)
    {
        WorldArchetypeTableItem archetypes = Archetype.CreateOrGetExistingArchetype(sourceLocation.ArchetypeID, this);

        ref EntityLocation eloc = ref FindNewEntityLocation(out int id);

        ref var record = ref Unsafe.NullRef<EntityIDOnly>();
        ComponentStorageRecord[] write;
        Archetype inserted;

        if (AllowStructualChanges)
        {
            inserted = archetypes.Archetype;
            write = archetypes.Archetype.Components;
            record = ref archetypes.Archetype.CreateEntityLocation(EntityFlags.None, out eloc);
        }
        else
        {
            // we don't need to manually set flags, they are already zeroed
            record = ref archetypes.Archetype.CreateDeferredEntityLocation(this, archetypes.DeferredCreationArchetype,
                ref eloc,
                out write,
                out inserted);
            DeferredCreationEntities.Push(id);
        }

        Entity entity = new Entity(WorldID, eloc.Version, id);
        record.Init(entity);

        //read source buffers after reserving - the reservation may have resized them
        for (int i = 1; i < write.Length; i++)
            Array.Copy(sourceLocation.Archetype.Components[i].Buffer, sourceLocation.Index, write[i].Buffer, eloc.Index, 1);

        if (sourceLocation.HasFlag(EntityFlags.HasHadSparseComponents))
        {
            eloc.Flags |= EntityFlags.HasHadSparseComponents;
            Bitset sourceBits = sourceLocation.Archetype.GetBitsetNoLazy(sourceLocation.Index);
            inserted.GetBitset(eloc.Index) = sourceBits;

            foreach (int sparseComponentId in sourceBits)
            {
                sourceWorld.WorldSparseSetTable.UnsafeArrayIndex(sparseComponentId)
                    .CopyTo(sourceEntityId, WorldSparseSetTable.UnsafeArrayIndex(sparseComponentId), id);
            }

            if (callIniters)
            {
                foreach (int sparseComponentId in sourceBits)
                    WorldSparseSetTable.UnsafeArrayIndex(sparseComponentId).Init(entity);
            }
        }
        else
        {
            inserted.ClearBitset(eloc.Index);
        }

        if (callIniters)
        {
            for (int i = 1; i < write.Length; i++)
                write[i].CallIniter(entity, eloc.Index);
        }

        if (callEvents)
            EntityCreatedEvent.Invoke(entity);

        return entity;
    }

    /// <summary>
    /// Updates all component instances in the world that implement a component interface, e.g., <see cref="IUpdate"/>
    /// </summary>
    public void Update(bool exclusiveUpdate = false)
    {
        EnterWorldUpdateMethod();
        EnterDisallowState();
        UpdateFilter? appliesTo = default;
        try
        {
            appliesTo = _updatesByAttributes.GetValueRefOrAddDefault(exclusiveUpdate ? typeof(ExclusiveUpdate) : typeof(void), out _)
                ??= new UpdateFilter(this, typeof(void), exclusiveUpdate ? UpdateFilterMode.Exclusive : UpdateFilterMode.AllMethods);
            appliesTo.Update();
        }
        finally
        {
            ExitWorldUpdateMethod();
            ExitDisallowState(appliesTo, UpdateDeferredCreationEntities);
        }
    }

    /// <summary>
    /// Updates all component instances in the world that implement a component interface and have update methods with the <typeparamref name="T"/> attribute
    /// </summary>
    /// <typeparam name="T">The type of attribute to filter</typeparam>
    public void Update<T>() where T : UpdateTypeAttribute => Update(typeof(T));

    /// <summary>
    /// Updates all component instances in the world that implement a component interface and have update methods with an attribute of type <paramref name="attributeType"/>
    /// </summary>
    /// <param name="attributeType">The attribute type to filter</param>
    public void Update(Type attributeType)
    {
        EnterWorldUpdateMethod();
        EnterDisallowState();
        UpdateFilter? appliesTo = default;
        try
        {
            appliesTo = _updatesByAttributes.GetValueRefOrAddDefault(attributeType, out _) ??= new UpdateFilter(this, attributeType, UpdateFilterMode.Attribute);
            appliesTo.Update();
        }
        finally
        {
            ExitWorldUpdateMethod();
            ExitDisallowState(appliesTo, UpdateDeferredCreationEntities);
        }
    }

    /// <summary>
    /// Updates all instances of a specific component type.
    /// </summary>
    /// <param name="componentType"></param>
    public void UpdateComponent(ComponentID componentType)
    {
        EnterWorldUpdateMethod();
        EnterDisallowState();
        SingleComponentUpdateFilter? singleComponent = null;

        try
        {
            singleComponent = _singleComponentUpdates.GetValueRefOrAddDefault(componentType, out _) ??= new(this, componentType);
            singleComponent.Update();
        }
        finally
        {
            ExitWorldUpdateMethod();
            ExitDisallowState(singleComponent, UpdateDeferredCreationEntities);
        }
    }

    internal void ArchetypeAdded(Archetype archetype, Archetype temporaryCreationArchetype)
    {
        if (!GlobalWorldTables.HasTag(archetype.ID, Tag<Disable>.ID))
            EnabledArchetypes.Push(archetype.ID);
        foreach (var qkvp in QueryCache)
            qkvp.TryAttachArchetype(archetype);
        foreach (var fkvp in _updatesByAttributes)
            fkvp.Value.ArchetypeAdded(archetype);
        foreach (var fkvp in _singleComponentUpdates)
            fkvp.Value.ArchetypeAdded(archetype);
    }

    /// <summary>
    /// Creates a query with the specified rules non-generically.
    /// </summary>
    /// <param name="rules">The rules to filter entities by.</param>
    /// <remarks>The created query is not cached; it is reccomended to avoid duplicate query objects.</remarks>
    /// <returns>A query that represents entities that fullfill the ruleset.</returns>
    public Query CreateQuery(ImmutableArray<Rule> rules) => new(CreateQueryImpl(rules));

    internal QueryImpl CreateQueryImpl(ImmutableArray<Rule> rules)
    {
        QueryImpl q = new QueryImpl(this, rules);
        QueryCache.Push(q);
        foreach (ref var element in WorldArchetypeTable.AsSpan())
            if (element.Archetype is not null)
                q.TryAttachArchetype(element.Archetype);
        return q;
    }

    /// <summary>
    /// Returns a query builder that can be used to create a query with the specified rules.
    /// </summary>
    public QueryBuilder CreateQuery() => new QueryBuilder(this);

    internal Query CreateQueryFromSpan(ReadOnlySpan<Rule> rules) => CreateQuery(MemoryHelpers.ReadOnlySpanToImmutableArray(rules));

    internal Query BuildQuery<T>(Func<QueryImpl, Query>? typedQueryFactory = null)
        where T : struct, IQueryBuilder
    {
        ref Query query = ref QueryInfo<T>.Queries[WorldID];
        if(query is null)
        {
            QueryImpl queryImpl = QueryInfo<T>.Build(this);
            query = typedQueryFactory?.Invoke(queryImpl) ?? new Query(queryImpl);
            _queryDisposeCallbacks += QueryInfo<T>.Queries.Remove;
        }
        else if(typedQueryFactory is not null && query.GetType() == typeof(Query))
        {
            // upgrade cache
            query = typedQueryFactory.Invoke(query.Impl);
        }
        return query;
    }

    internal static class QueryInfo<T>
        where T : struct, IQueryBuilder
    {
        public static readonly ShortSparseSet<Query> Queries = new();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static QueryImpl Build(World world)
        {
            List<Rule> rules = [];
            default(T).AddRules(rules);
            return world.CreateQueryImpl(rules.ToImmutableArray());
        }
    }

    internal void UpdateArchetypeTable(int newSize)
    {
        Debug.Assert(newSize > WorldArchetypeTable.Length);

        Array.Resize(ref WorldArchetypeTable, newSize);

        //World world = GlobalWorldTables.Worlds[WorldID];
    }

    internal void GrowLinkTable(int newSize)
    {
        int previousSize = WorldLinkTable.Length;
        Array.Resize(ref WorldLinkTable, newSize);

        for (int i = previousSize; i < WorldLinkTable.Length; i++)
        {
            WorldLinkTable[i] = new LinkTable();
        }
    }

    internal void EnterDisallowState()
    {
        if (Interlocked.Increment(ref _allowStructuralChanges) == 0)
        {
            Interlocked.Increment(ref _allowStructuralChanges);
        }
    }

    const int DeferredEntityOperationRecursionLimit = 200;

    internal void ExitDisallowState(IComponentUpdateFilter? filterUsed, bool updateDeferredEntities = false)
    {
        if (Interlocked.Decrement(ref _allowStructuralChanges) == 0)
        {
            try
            {
                if (DeferredCreationArchetypes.Count > 0)
                {
                    if (updateDeferredEntities)
                    {
                        Debug.Assert(filterUsed is not null);
                        ResolveUpdateDeferredCreationEntities(filterUsed);
                    }
                    else
                    {
                        foreach (var (archetype, tmp, _) in DeferredCreationArchetypes.AsSpan())
                            archetype.ResolveDeferredEntityCreations(this, tmp);
                    }
                }
            }
            finally
            {
                DeferredCreationArchetypes.ClearWithoutClearingGCReferences();
                DeferredCreationEntities.Clear();
                Interlocked.Decrement(ref _allowStructuralChanges);
            }

            int count = 0;
            while (WorldUpdateCommandBuffer.Playback())
                if (++count > DeferredEntityOperationRecursionLimit)
                    FrentExceptions.Throw_InvalidOperationException("Deferred entity creation recursion limit exceeded! Are your component events creating command buffer items? (which create more command buffer items...)?");
        }
    }

    private void ResolveUpdateDeferredCreationEntities(IComponentUpdateFilter filterUsed)
    {
        Span<ArchetypeDeferredUpdateRecord> resolveArchetypes = DeferredCreationArchetypes.AsSpan();
        Span<int> resolveEntities = DeferredCreationEntities.AsSpan();

        Interlocked.Increment(ref _allowStructuralChanges);

        try
        {
            int createRecursionCount = 0;
            while (resolveArchetypes.Length != 0)
            {
                foreach (var (archetype, tmp, _) in resolveArchetypes)
                    archetype.ResolveDeferredEntityCreations(this, tmp);

                (_altDeferredCreationArchetypes, DeferredCreationArchetypes) = (DeferredCreationArchetypes, _altDeferredCreationArchetypes);
                (_altDeferredCreationEntities, DeferredCreationEntities) = (DeferredCreationEntities, _altDeferredCreationEntities);
                DeferredCreationArchetypes.ClearWithoutClearingGCReferences();
                DeferredCreationEntities.Clear();

                filterUsed.UpdateSubset(resolveArchetypes, resolveEntities);

                resolveArchetypes = DeferredCreationArchetypes.AsSpan();
                resolveEntities = DeferredCreationEntities.AsSpan();

                if (++createRecursionCount > DeferredEntityOperationRecursionLimit)
                {
                    FrentExceptions.Throw_InvalidOperationException("Deferred entity creation recursion limit exceeded! Are your components creating entities (which create more entities...)?");
                }
            }
        }
        finally
        {
            foreach (var (archetype, tmp, _) in DeferredCreationArchetypes.AsSpan())
                archetype.ResolveDeferredEntityCreations(this, tmp);

            DeferredCreationArchetypes.ClearWithoutClearingGCReferences();
            DeferredCreationEntities.Clear();
            _altDeferredCreationArchetypes.ClearWithoutClearingGCReferences();
            _altDeferredCreationEntities.Clear();
            Interlocked.Decrement(ref _allowStructuralChanges);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref EventRecord TryGetEventData(EntityLocation entityLocation, EntityIDOnly entity, EntityFlags eventType, out bool exists)
    {
        if (entityLocation.HasFlag(eventType))
        {
            exists = true;
            return ref EventLookup.GetValueRefOrNullRef(entity);
        }


        exists = false;
        return ref Unsafe.NullRef<EventRecord>();
    }

    internal bool AllowStructualChanges => _allowStructuralChanges == -1;

    /// <summary>
    /// Disposes of the <see cref="World"/>.
    /// </summary>
    public void Dispose()
    {
        if (_isDisposed)
            return;
        _isDisposed = true;

        Span<EntityLocation> tableItems = EntityTable.AsSpan();
        for (int i = 0; i < tableItems.Length; i++)
        {
            ref EntityLocation item = ref tableItems[i];
            if (item.Archetype is null)
                continue;
            DeleteEntity(new Entity(WorldID, item.Version, i), ref item);
        }


        GlobalWorldTables.Worlds[WorldID] = null!;
        _queryDisposeCallbacks?.Invoke(WorldID);
        _queryDisposeCallbacks = null;
        _sharedCountdown.Dispose();

        //EntityTable.Dispose();
    }

    /// <summary>
    /// Creates an <see cref="Entity"/>.
    /// </summary>
    /// <param name="components">The components to use.</param>
    /// <param name="tags">The tags to use.</param>
    /// <returns>The created entity.</returns>
    public Entity CreateFromObjects(ReadOnlySpan<object> components, ReadOnlySpan<TagID> tags = default)
    {
        if (components.Length > MemoryHelpers.MaxComponentCount)
            throw new ArgumentException("Max 127 components on an entity", nameof(components));

        using ComponentHandleArray componentHandles = stackalloc ComponentHandle[components.Length];

        for (int i = 0; i < componentHandles.Length; i++)
            componentHandles[i] = ComponentHandle.CreateFromBoxed(components[i]);

        return CreateFromHandles(componentHandles.Span, tags);
    }

    /// <summary>
    /// Creates an <see cref="Entity"/> from a set of component handles. The handles are not disposed.
    /// </summary>
    /// <returns>The created entity.</returns>
    public Entity CreateFromHandles(ReadOnlySpan<ComponentHandle> componentHandles, ReadOnlySpan<TagID> tags = default)
    {
        if (componentHandles.Length > MemoryHelpers.MaxComponentCount)
            throw new ArgumentException("Max 127 components on an entity", nameof(componentHandles));

        ref EntityLocation loc = ref FindNewEntityLocation(out int id);

        return CreateFromHandlesCore(id, ref loc, componentHandles, tags);
    }

    internal Entity CreateFromHandlesCore(int id, ref EntityLocation eloc, ReadOnlySpan<ComponentHandle> componentHandles, ReadOnlySpan<TagID> tags = default)
    {
        Span<ComponentID> componentIDs = stackalloc ComponentID[componentHandles.Length];
        Span<int> sparseComponentIndicies = stackalloc int[componentHandles.Length];
        Bitset sparseComponentsToCreate = default;
        bool hasSparseComponent = false;

        int archetypeicalComponentIdsIndex = 0;
        for (int i = 0; i < componentHandles.Length; i++)
        {
            ComponentID compId = componentHandles[i].ComponentID;
            int sparseIndex = componentHandles[i].ComponentID.SparseIndex;
            if (sparseIndex == 0)
            {
                componentIDs[archetypeicalComponentIdsIndex++] = compId;
            }
            else
            {
                if (sparseComponentsToCreate.IsSet(sparseIndex))
                    FrentExceptions.Throw_ComponentAlreadyExistsException(compId.Type);

                sparseComponentsToCreate.Set(sparseIndex);
                sparseComponentIndicies[i] = sparseIndex;
                hasSparseComponent = true;
            }
        }

        WorldArchetypeTableItem archetypes = Archetype.CreateOrGetExistingArchetypes(componentIDs.Slice(0, archetypeicalComponentIdsIndex), tags, this);

        ref var archetypeEntityRecord = ref Unsafe.NullRef<EntityIDOnly>();

        Archetype inserted;
        if (AllowStructualChanges)
        {
            inserted = archetypes.Archetype;
            archetypeEntityRecord = ref archetypes.Archetype.CreateEntityLocation(EntityFlags.None, out eloc);
        }
        else
        {
            // we don't need to manually set flags, they are already zeroed
            archetypeEntityRecord = ref archetypes.Archetype.CreateDeferredEntityLocation(this, archetypes.DeferredCreationArchetype,
                ref eloc,
                out _,
                out inserted);
            DeferredCreationEntities.Push(id);
        }

        archetypeEntityRecord.Version = eloc.Version;
        archetypeEntityRecord.ID = id;

        #region Set Components & Bits
        ref Bitset bitset = ref Unsafe.NullRef<Bitset>();

        if (hasSparseComponent)
        {
            eloc.Flags |= EntityFlags.HasHadSparseComponents;
            bitset = ref inserted.GetBitset(eloc.Index);
            bitset = default;
        }
        else
        {
            inserted.ClearBitset(eloc.Index);
        }

        for (int i = 0; i < componentHandles.Length; i++)
        {
            int sparseIndex = sparseComponentIndicies[i];
            if (sparseIndex == 0)
            {
                inserted.GetComponentStorage(componentHandles[i].ComponentID)
                    .SetAt(null, componentHandles[i], eloc.Index);
            }
            else
            {
                WorldSparseSetTable[sparseIndex].Add(id, componentHandles[i]);
                bitset.Set(sparseIndex);
            }
        }
        #endregion

        Entity concreteEntity = new Entity(WorldID, eloc.Version, id);

        #region Initer
        for (int i = 0; i < componentHandles.Length; i++)
        {
            int sparseIndex = sparseComponentIndicies[i];
            if (sparseIndex == 0)
            {
                inserted.GetComponentStorage(componentHandles[i].ComponentID)
                    .CallIniter(concreteEntity, eloc.Index);
            }
            else
            {
                WorldSparseSetTable[sparseIndex].Init(concreteEntity);
            }
        }
        #endregion Initer

        EntityCreatedEvent.Invoke(concreteEntity);

        return concreteEntity;
    }

    /// <summary>
    /// Creates an <see cref="Entity"/> with zero components.
    /// </summary>
    /// <returns>The entity that was created.</returns>
    public Entity Create()
    {
        var entity = CreateEntityWithoutEvent();
        EntityCreatedEvent.Invoke(entity);
        return entity;
    }

    internal Entity CreateEntityWithoutEvent()
    {
        ref EntityIDOnly entityOnArchetype = ref DefaultArchetype.CreateEntityLocation(EntityFlags.None, out var eloc);
        Entity result = CreateEntityFromLocation(eloc);
        entityOnArchetype.Init(result);
        return result;
    }

    /// <summary>
    /// Finds a free slot in the entity table. <see cref="EntityLocation.Version"/> is the only field that is initalized.
    /// </summary>
    internal ref EntityLocation FindNewEntityLocation(out int index)
    {
        int free = _freelist;
        if (free == -1)
        {
            int entityId = NextEntityID++;
            ref EntityLocation slot = ref EntityTable[entityId];
            index = entityId;
            return ref slot;
        }
        else
        {
            ref EntityLocation location = ref EntityTable[free];
            index = free;
            _freelist = location.Index /*next*/;
            _freeListCount--;
            return ref location;
        }

    }

    #region World Link IDs

    // 0 is null link id
    // this is different from LinkID
    // LinkID is the type of the link
    // this is an id assigned to an entity like EntityID
    // that is used to get all link info
    private int _nextLinkID = 1;
    private FastStack<int> _recycledLinkIDs = FastStack<int>.Create(4);

    internal int CreateLinkID()
    {
        if (_recycledLinkIDs.TryPop(out int recycled))
            return recycled;

        int newId = _nextLinkID++;
        if (newId >= AssociatedLinks.Length)
            GrowAssociatedLinkIDArray();
        return newId;
    }

    private void GrowAssociatedLinkIDArray()
    {
        int oldLength = AssociatedLinks.Length;
        Array.Resize(ref AssociatedLinks, Math.Max(1, oldLength) * 2);
        var links = AssociatedLinks;
        for (int i = oldLength; i < links.Length; i++)
        {
            links[i] = FastStack<LinkID>.Create(1);
        }
    }

    internal void RecycleLinkID(int linkID)
    {
        Debug.Assert(linkID != 0);
        AssociatedLinks[linkID].Clear();
        _recycledLinkIDs.Push(linkID);
    }

    internal void UpdateLinkReferences(int worldLinkId, Archetype archetype, int row)
    {
        LinkTable[] tables = WorldLinkTable;

        foreach (LinkID linkKind in AssociatedLinks[worldLinkId])
        {
            ref LinkTable table = ref tables.UnsafeArrayIndex(linkKind.RawValue);
            LinkTableEntry[] outgoing = table.Outgoing;
            LinkTableEntry[] incoming = table.Incoming;

            if ((uint)worldLinkId < (uint)outgoing.Length)
                outgoing[worldLinkId].UpdateMirrors(incoming, archetype, row);
            if ((uint)worldLinkId < (uint)incoming.Length)
                incoming[worldLinkId].UpdateMirrors(outgoing, archetype, row);
        }
    }

    internal void UnlinkAll(int worldLinkId)
    {
        LinkTable[] tables = WorldLinkTable;

        foreach (LinkID linkKind in AssociatedLinks[worldLinkId])
        {
            ref LinkTable table = ref tables.UnsafeArrayIndex(linkKind.RawValue);
            LinkTableEntry[] outgoing = table.Outgoing;
            LinkTableEntry[] incoming = table.Incoming;

            if ((uint)worldLinkId < (uint)outgoing.Length)
            {
                ref LinkTableEntry entryo = ref outgoing[worldLinkId];
                entryo.RemoveAllOpposing(incoming, outgoing);
                entryo.Clear();
            }

            if ((uint)worldLinkId < (uint)incoming.Length)
            {
                ref LinkTableEntry entryi = ref incoming[worldLinkId];
                entryi.RemoveAllOpposing(outgoing, incoming);
                entryi.Clear();
            }
        }
    }
#endregion

    internal void InvokeEntityCreated(Entity entity)
    {
        EntityCreatedEvent.Invoke(entity);
    }

    /// <summary>
    /// Allocates memory sufficient to store <paramref name="count"/> entities of a type
    /// </summary>
    /// <param name="entityType">The types of the entity to allocate for</param>
    /// <param name="count">Number of entity spaces to allocate</param>
    /// <remarks>Use this method when creating a large number of entities</remarks>
    public void EnsureCapacity(ArchetypeID entityType, int count)
    {
        if (count < 1)
            return;
        Archetype archetype = Archetype.CreateOrGetExistingArchetype(entityType, this).Archetype;
        EnsureCapacityCore(archetype, count);
    }

    internal void EnsureCapacityCore(Archetype archetype, int count)
    {
        if (count < 1)
            throw new ArgumentOutOfRangeException("Count must be positive", nameof(count));
        archetype.EnsureCapacity(count);
        EntityTable.EnsureCapacity(count + EntityCount);
    }

    internal class NullUniformProvider : IUniformProvider
    {
        internal static NullUniformProvider Instance { get; } = new NullUniformProvider();

        [DebuggerHidden]
        public T GetUniform<T>()
        {
            throw new InvalidOperationException("Initialize the world with an IUniformProvider in order to use uniforms");
        }
    }

    private sealed class ExclusiveUpdate;
}
