using System;
using Soup.Runtime.Blackboards;
using UnityEngine;

namespace Soup.Runtime
{
    /// <summary>
    /// Context provided to every node while it's actively running. This class provides everything needed for a node to run.
    /// </summary>
    public sealed class NodeExecutionContext
    {
        private readonly Action<NodeExecutionContext, OutportEdge> m_requestTransition;
        private readonly Action<NodeExecutionContext, OutportEdge> m_pushEdgeToReturnStack;

        public ANode Node { get; }
        public NodeRuntimeState RuntimeState { get; }
        public AGraphProperties GraphProperties { get; }
        public Blackboard Blackboard { get; }

        internal NodeExecutionContext(ANode node, NodeRuntimeState runtimeState, AGraphProperties graphProperties, Blackboard blackboard, Action<NodeExecutionContext, OutportEdge> requestTransition, Action<NodeExecutionContext, OutportEdge> pushEdgeToReturnStack)
        {
            Node = node;
            RuntimeState = runtimeState ?? new EmptyNodeRuntimeState();
            GraphProperties = graphProperties;
            Blackboard = blackboard;
            m_requestTransition = requestTransition;
            m_pushEdgeToReturnStack = pushEdgeToReturnStack;
        }

        public void TraverseEdge(string outportId)
        {
            OutportEdge edge = Node.GetOutportEdge(outportId);
            if (edge == null)
            {
                Debug.LogError($"'{Node.GetType().Name}' has no outport '{outportId}'. It must match an outport id from DefineOutports. Stopping the graph.");
                StopGraph();
                return;
            }

            m_requestTransition.Invoke(this, edge);
        }

        public void PushEdgeToReturnStack(string outportId)
        {
            OutportEdge edge = Node.GetOutportEdge(outportId);
            if (edge == null)
            {
                Debug.LogError($"'{Node.GetType().Name}' has no outport '{outportId}' to push. It must match an outport id from DefineOutports. Skipping.");
                return;
            }

            m_pushEdgeToReturnStack.Invoke(this, edge);
        }
        
        public void StopGraph()
        {
            m_requestTransition.Invoke(this, null);
        }
    }
}
