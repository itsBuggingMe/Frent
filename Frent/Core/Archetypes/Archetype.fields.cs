using Frent.Collections;
using Frent.Updating;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Frent.Core.Archetypes;

//56 bytes total - 16 header + mt, 8 comps, 8 entities, 8 table, 8 sparse bits, 6 ids and tracking, 2 padding
partial class Archetype(ArchetypeID archetypeID, ComponentStorageRecord[] components, bool isTempCreateArchetype)
{
    //8
    internal readonly ComponentStorageRecord[] Components = components;

    //8
    //we include version
    //this is so we dont need to lookup
    //the world table every time
    private EntityIDOnly[] _entities = isTempCreateArchetype ? Array.Empty<EntityIDOnly>() : new EntityIDOnly[1];

    //8
    //information for tag existence & component index per id
    //updated by static methods
    //saves a lookup on hot paths
    internal byte[] ComponentTagTable = GlobalWorldTables.ComponentTagLocationTable[archetypeID.RawIndex];


    // 8
    // lazy per entity data on what sparse components an entity has based on sparse index.
    // we store this here since it's used in entity filtering in systems
    // also get to save some memory
    // even if it does increase archetype overhead a bit
    private Bitset[] _sparseBits = [];
    // lazy per entity data on an entity's world link table id
    // entities do not have a link id until a link is created which is permanent after it is set
    // Usage is roughly World.LinkTables[LinkID][_globalLinkIDs[Archetype Row]];
    private int[] _worldLinkIDs = [];
    //2
    private readonly ArchetypeID _archetypeID = archetypeID;
    //4
    /// <summary>
    /// The next component index or deferred entity count
    /// </summary>
    /// <remarks>
    /// You can think of this as a discrimminated union. Next component index is the non-deferred count of a normal archetype. 
    /// Deferred entity count is the total number of deferred entities, some of which may be stored directly on the normal archetype.
    /// </remarks>
    private int _nextComponentIndexOrDeferredEntityCount = 0;
    private int _deferredSpillStart;

#if DEBUG
    private ref int NextComponentIndex
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            Debug.Assert(!_isTempCreationArchetype, "NextComponentIndex called on non-temp creation archetype");
            return ref _nextComponentIndexOrDeferredEntityCount;
        }
    }

    private ref int DeferredEntityCount
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            Debug.Assert(_isTempCreationArchetype, "DeferredEntityCount called on temp creation archetype");
            return ref _nextComponentIndexOrDeferredEntityCount;
        }
    }

    private readonly bool _isTempCreationArchetype = isTempCreateArchetype;
#else
    private ref int NextComponentIndex => ref _nextComponentIndexOrDeferredEntityCount;
    private ref int DeferredEntityCount => ref _nextComponentIndexOrDeferredEntityCount;
#endif
}