import React from 'react';
import { createRoot } from 'react-dom/client';
import App from './App';
import ExecutionApp from './ExecutionApp';
import '@xyflow/react/dist/style.css';
import './style.css';

const executions = new URLSearchParams(location.search).has('executions');
document.title = executions ? 'Workflow execution console' : 'Workflow Core editor';
createRoot(document.getElementById('root')!).render(<React.StrictMode>{executions ? <ExecutionApp /> : <App />}</React.StrictMode>);
