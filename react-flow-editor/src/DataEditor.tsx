import { useEffect, useRef, useState } from 'react';
import { addDataField, parseData } from './data';
import type { JsonObject } from './model';

/** Callbacks share only validated initial data and the browser-unload warning state. */
interface DataEditorProps {
  /** Supplies the last applied input object for binding suggestions. */
  onDataChange: (data: JsonObject) => void;
  /** Reports whether the locally edited data differs from the opened file. */
  onUnsavedChange: (unsaved: boolean) => void;
  /** Warns when dictionary binding shortcuts do not match the workflow's data type. */
  dictionaryData: boolean;
}

/** Edits a separate local input file; the final shared data is the workflow's output object. */
export default function DataEditor({ onDataChange, onUnsavedChange, dictionaryData }: DataEditorProps) {
  const [text, setText] = useState('{}');
  const [applied, setApplied] = useState('{}');
  const [original, setOriginal] = useState('{}');
  const [fileName, setFileName] = useState('workflow-data.json');
  const [key, setKey] = useState('');
  const [value, setValue] = useState('""');
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const fileInput = useRef<HTMLInputElement>(null);
  const dirty = text !== applied;
  const unsaved = text !== original;
  useEffect(() => onUnsavedChange(unsaved), [onUnsavedChange, unsaved]);

  /** Load locally and preserve the previous document if parsing or confirmation fails. */
  const open = async (file: File) => {
    if (unsaved && !window.confirm('Discard changes to the current input data?')) return;
    try {
      const data = parseData(await file.text());
      const formatted = JSON.stringify(data, null, 2);
      setText(formatted); setApplied(formatted); setOriginal(formatted); setFileName(file.name);
      onDataChange(data); setError(''); setNotice(`Opened ${file.name}; the original file is untouched.`);
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
  };
  /** Start a new independent input object without changing workflow JSON. */
  const create = () => {
    if (unsaved && !window.confirm('Discard changes to the current input data?')) return;
    setText('{}'); setApplied('{}'); setOriginal('{}'); setFileName('workflow-data.json');
    onDataChange({}); setKey(''); setValue('""'); setError(''); setNotice('Created an empty input object.');
  };
  /** Apply only validated data, leaving an invalid draft available for correction. */
  const apply = () => {
    try {
      const data = parseData(text);
      const formatted = JSON.stringify(data, null, 2);
      setText(formatted); setApplied(formatted); onDataChange(data);
      setError(''); setNotice('Input data applied for binding suggestions. Download it to use with the CLI.');
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
  };
  /** Add a property to the current JSON draft without replacing an existing field. */
  const add = () => {
    try {
      const updated = addDataField(parseData(text), key, value);
      setText(JSON.stringify(updated, null, 2)); setKey(''); setValue('""'); setError(''); setNotice('');
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
  };
  /** Download only an applied document; neither the workflow nor source data is overwritten. */
  const download = () => {
    if (dirty) { setError('Apply input data changes before downloading.'); return; }
    const url = URL.createObjectURL(new Blob([`${applied}\n`], { type: 'application/json' }));
    const anchor = document.createElement('a');
    anchor.href = url; anchor.download = fileName.replace(/\.json$/i, '') + '.edited.json'; anchor.click();
    window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    setError(''); setNotice('Data download requested. Use the downloaded file with workflow-cli run --data.');
  };

  return <details className="data-editor">
    <summary>Input and output data {unsaved ? '(edited)' : ''}</summary>
    <p>Input is a separate JSON object. The workflow shares and updates it; final data is the output object. Map step outputs to data fields to set them.</p>
    {!dictionaryData && <p>This workflow specifies a custom data type. Dictionary binding shortcuts are unavailable; its input and output expressions may differ.</p>}
    <p>Current input: <strong>{fileName}</strong></p>
    <input ref={fileInput} type="file" accept=".json,application/json" hidden onChange={e => { const file = e.target.files?.[0]; if (file) void open(file); e.target.value = ''; }} />
    <div className="row"><button onClick={create}>New input</button><button onClick={() => fileInput.current?.click()}>Open input data</button><button onClick={download}>Download input data</button></div>
    <label>New field name<input value={key} onChange={e => setKey(e.target.value)} placeholder="e.g. name" /></label>
    <label>Initial value (JSON)<input value={value} onChange={e => setValue(e.target.value)} placeholder={'"example"'} /></label>
    <button onClick={add} disabled={!key.trim()}>Add data field</button>
    <label>Input object JSON {dirty && '(unapplied changes)'}<textarea rows={7} spellCheck={false} value={text} onChange={e => setText(e.target.value)} /></label>
    <div className="row"><button onClick={apply} disabled={!dirty}>Apply data</button><button onClick={() => { setText(applied); setError(''); }} disabled={!dirty}>Discard data draft</button></div>
    <p>The editor does not run the workflow or save this data into the workflow JSON. Run with <code>--data &lt;input-file&gt;</code> to use it.</p>
    {error && <p role="alert" className="error">{error}</p>}
    {notice && <p className="notice">{notice}</p>}
  </details>;
}
