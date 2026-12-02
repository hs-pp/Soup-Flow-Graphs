using System;
using System.Collections.Generic;
using Soup.Runtime.Blackboards;
using Soup.Runtime.BuiltInNodes;
using UnityEngine;

namespace Soup.Runtime
{
    /// <summary>
    /// Pure C# class for running a flow graph. Can only run a graph once. Create a fresh GraphRunner for every run.
    /// Also make sure to call UpdateGraph() on tick.
    /// </summary>
    public sealed class GraphRunner
    {
        private enum RunState
        {
            NotStarted,
            Running,
            Stopped,
        }

        public NodeCollection NodeCollection { get; }
        public AGraphProperties GraphProperties { get; }
        public Blackboard Blackboard { get; }
        public ANode ActiveNode { get; private set; }

        private RunState m_state = RunState.NotStarted;
        public bool IsRunning => m_state == RunState.Running;
        private NodeExecutionContext m_activeContext;
        
        private bool m_operationRunning;
        private bool m_stopRequested;
        
        /** The transition waiting for the next tick. Null when not transitioning, or equals STOP_GRAPH_EDGE if we're at the end of the graph.*/
        private OutportEdge m_pendingEdge;
        private static readonly OutportEdge STOP_GRAPH_EDGE = new();

        /** Edges nodes pushed with PushEdgeToReturnStack. A dead end takes the newest edge from the stack instead of ending the run. */
        private readonly Stack<OutportEdge> m_returnStack = new();

        public event Action OnGraphStart = null;
        public event Action OnGraphStop = null;
        public event Action<ANode> OnActiveNodeChanged = null;

        public GraphRunner(NodeCollection nodeCollection, AGraphProperties graphProperties, Blackboard blackboard)
        {
            NodeCollection = nodeCollection;
            GraphProperties = graphProperties;
            Blackboard = blackboard;
        }

        public void StartGraph()
        {
            if (m_state != RunState.NotStarted)
            {
                Debug.LogError("A GraphRunner runs once. Create a new one to run again.");
                return;
            }

            EntryNode entryNode = NodeCollection?.EntryNode;
            if (entryNode == null)
            {
                Debug.LogError("GraphRunner could not start because there is no entry node.");
                m_state = RunState.Stopped;
                return;
            }

            BeginOperation();
            m_state = RunState.Running;
            OnGraphStart?.Invoke();
            ActivateNode(entryNode);
            EndOperation();
        }

        /// <summary>
        /// Starts the graph partway at node, which resumes with runtimeState through OnNodeResume.
        /// Use this to restore a run, for example after loading. The return stack starts empty.
        /// </summary>
        public void StartGraphAt(ANode node, NodeRuntimeState runtimeState)
        {
            if (m_state != RunState.NotStarted)
            {
                Debug.LogError("A GraphRunner runs once. Create a new one to run again.");
                return;
            }

            if (node == null || runtimeState == null)
            {
                Debug.LogError("GraphRunner could not start partway because the node or its runtime state is null.");
                m_state = RunState.Stopped;
                return;
            }

            BeginOperation();
            m_state = RunState.Running;
            OnGraphStart?.Invoke();
            ActivateNode(node, runtimeState);
            EndOperation();
        }

        public void UpdateGraph()
        {
            if (m_state != RunState.Running || m_operationRunning)
            {
                return;
            }

            BeginOperation();
            if (m_pendingEdge != null) // Handle the transition to next node and nothing else.
            {
                CommitPendingTransition();
            }
            else // Call node update
            {
                try
                {
                    ActiveNode.OnNodeUpdate(m_activeContext);
                }
                catch (Exception exception)
                {
                    Debug.LogException(exception);
                    m_stopRequested = true;
                }
            }
            EndOperation();
        }

        public void StopGraph()
        {
            if (m_state != RunState.Running)
            {
                return;
            }

            if (m_operationRunning)
            {
                m_stopRequested = true;
                return;
            }

            BeginOperation();
            EndRun();
            EndOperation();
        }

        private void RequestTransition(NodeExecutionContext context, OutportEdge edge)
        {
            if (context != m_activeContext)
            {
                Debug.LogError($"'{context.Node.GetType().Name}' requested a transition from an old context. Ignoring.");
                return;
            }

            if (m_pendingEdge != null)
            {
                Debug.LogWarning("A transition was already requested this tick. Ignoring this request.");
                return;
            }

            m_pendingEdge = edge;
            if (m_pendingEdge == null) // if passed in edge was null, we want to stop graph.
            {
                m_pendingEdge = STOP_GRAPH_EDGE;
            }
        }

        private void PushEdgeToReturnStack(NodeExecutionContext context, OutportEdge edge)
        {
            if (context != m_activeContext)
            {
                Debug.LogError($"'{context.Node.GetType().Name}' pushed an edge from an old context. Ignoring.");
                return;
            }

            // Don't add non-existent edges
            if (string.IsNullOrEmpty(edge.ConnectedNodeId))
            {
                return;
            }
            
            m_returnStack.Push(edge);
        }

        private void CommitPendingTransition()
        {
            OutportEdge edge = m_pendingEdge;
            if (edge != STOP_GRAPH_EDGE && string.IsNullOrEmpty(edge.ConnectedNodeId) && m_returnStack.Count > 0) // if the transition leads to a dead end, pop from the return stack.
            {
                edge = m_returnStack.Pop();
            }

            ANode nextNode = FindTargetNode(edge);

            DeactivateNode();
            if (nextNode == null || m_stopRequested)
            {
                EndRun();
                return;
            }

            ActivateNode(nextNode);
        }

        private ANode FindTargetNode(OutportEdge edge)
        {
            string targetNodeId = edge?.ConnectedNodeId;
            if (string.IsNullOrEmpty(targetNodeId))
            {
                return null;
            }

            ANode node = NodeCollection.GetNodeById(targetNodeId);
            if (node == null)
            {
                Debug.LogError($"Transition target node '{targetNodeId}' was not found.");
            }

            return node;
        }

        /// <summary>
        /// A null resumeState enters the node fresh. Otherwise the node resumes with that state.
        /// </summary>
        private void ActivateNode(ANode node, NodeRuntimeState resumeState = null)
        {
            ActiveNode = node;
            OnActiveNodeChanged?.Invoke(ActiveNode);
            try
            {
                // We create a new context for every node we enter.
                NodeRuntimeState runtimeState = resumeState ?? node.CreateRuntimeState();
                m_activeContext = new NodeExecutionContext(node, runtimeState, GraphProperties, Blackboard, RequestTransition, PushEdgeToReturnStack);
                if (resumeState != null)
                {
                    node.OnNodeResume(m_activeContext);
                }
                else
                {
                    node.OnNodeEnter(m_activeContext);
                }
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                m_stopRequested = true;
            }
        }

        private void DeactivateNode()
        {
            NodeExecutionContext context = m_activeContext;
            ActiveNode = null;
            m_activeContext = null;
            m_pendingEdge = null;

            if (context != null)
            {
                try
                {
                    context.Node.OnNodeExit(context);
                }
                catch (Exception exception)
                {
                    Debug.LogException(exception);
                    m_stopRequested = true;
                }
            }
        }

        private void EndRun()
        {
            DeactivateNode();
            m_state = RunState.Stopped;
            OnGraphStop?.Invoke();
        }

        private void BeginOperation()
        {
            m_operationRunning = true;
        }

        private void EndOperation()
        {
            m_operationRunning = false;
            if (m_stopRequested)
            {
                m_stopRequested = false;
                StopGraph();
            }
        }
    }
}
