import { Handle, Position, type NodeProps } from '@xyflow/react';

/** Render the catalog type and workflow identity without adding serialized properties. */
export default function WorkflowStepNode({ data }: NodeProps) {
  const label = String(data.label);
  const name = String(data.name);
  return <div className="workflow-step">
    <Handle type="target" position={Position.Top} />
    <div className="workflow-step-type">
      <span className="workflow-step-icon" aria-hidden="true">{Array.from(label.trim())[0]?.toLocaleUpperCase() ?? '◆'}</span>
      <span>{label}</span>
    </div>
    <div className="workflow-step-id">{name || String(data.id)}</div>
    {name && name !== data.id && <div className="workflow-step-name">ID: {String(data.id)}</div>}
    {typeof data.summary === 'string' && <div className="workflow-step-summary">{data.summary}</div>}
    <Handle type="source" position={Position.Bottom} />
  </div>;
}
