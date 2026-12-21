import { useState } from 'react';

export default function LicenseNotices() {
  const [message, setMessage] = useState('');
  async function download() {
    try {
      const response = await fetch('/api/notices'); if (!response.ok) throw new Error('Notices are available in the packaged desktop build.');
      const blob = await response.blob(); const url = URL.createObjectURL(blob); const link = document.createElement('a'); link.href = url; link.download = 'SQLDiff-ThirdParty-Notices.zip'; link.click(); window.setTimeout(() => URL.revokeObjectURL(url), 1000); setMessage('');
    } catch (e) { setMessage(e instanceof Error ? e.message : 'Could not export notices.'); }
  }
  return <span><button style={{ padding: 8 }} onClick={() => void download()}>Licenses</button>{message && <span role="status">{message}</span>}</span>;
}
