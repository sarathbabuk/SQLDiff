import React, { useState, useEffect, useRef } from 'react';
import { 
  Database, Play, RefreshCw, AlertTriangle, CheckCircle2, 
  FileText, Check, Copy, Code, Search, ArrowUpDown,
  ShieldAlert, ShieldCheck, Download, Trash2, Bookmark,
  Clock, ChevronDown, X, Terminal, RotateCcw,
  Edit2, Eye, EyeOff, Activity, Plus
} from 'lucide-react';
import MonacoEditor, { DiffEditor } from '@monaco-editor/react';
import type { ConnectionConfig, ConnectionProfile, RecentConnection, EnvironmentType } from './types/profiles';
import { 
  generateHtmlReport, 
  generateMarkdownReport, 
  generateCsvReport, 
  generateJsonReport, 
  downloadFile
} from './services/reportGenerator';
import type { DiffReportItem } from './services/reportGenerator';

import DeploymentHistory from './components/DeploymentHistory';
import ProjectManager from './components/ProjectManager';
import ProviderFields from './components/ProviderFields';
import SchemaDiagram from './components/SchemaDiagram';
import { connectionInputStyle as inputStyle, connectionSelectStyle as selectStyle } from './components/connectionControlStyles';
import MigrationManager from './components/MigrationManager';
import LicenseNotices from './components/LicenseNotices';
import { projectRequest, withoutPassword } from './services/projects';
import type { ComparisonProject } from './services/projects';

interface PreflightResult {
  canExecute: boolean;
  fingerprint: string;
  issues: { objectName: string; severity: 'Info' | 'Warning' | 'Blocker'; message: string; affectedRows?: number }[];
}

interface ConnectionTimeoutSelectorProps {
  value?: number;
  onChange: (val: number) => void;
  label?: string;
  disabled?: boolean;
}

function ConnectionTimeoutSelector({
  value = 15,
  onChange,
  label = "Connection Timeout",
  disabled = false
}: ConnectionTimeoutSelectorProps) {
  const currentVal = value && value > 0 ? value : 15;
  const isStandard = [15, 30, 60, 120].includes(currentVal);
  const [isCustomMode, setIsCustomMode] = useState(!isStandard);

  return (
    <div>
      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '3px' }}>
        <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'flex', alignItems: 'center', gap: '4px' }}>
          <Clock size={11} /> {label}
        </label>
        <span style={{ fontSize: '10px', color: 'var(--text-secondary)', fontWeight: '600' }}>{currentVal}s</span>
      </div>
      <div style={{ display: 'flex', gap: '6px' }}>
        <select
          disabled={disabled}
          value={isCustomMode ? "custom" : currentVal.toString()}
          onChange={e => {
            if (e.target.value === "custom") {
              setIsCustomMode(true);
            } else {
              setIsCustomMode(false);
              onChange(Number(e.target.value));
            }
          }}
          style={{
            flex: 1,
            backgroundColor: 'var(--bg-primary)',
            border: '1px solid var(--border-color)',
            borderRadius: '4px',
            color: 'var(--text-primary)',
            padding: '6px 8px',
            fontSize: '11px'
          }}
        >
          <option value="15">15s (Default)</option>
          <option value="30">30s (Extended)</option>
          <option value="60">60s (Slow / VPN / Cloud)</option>
          <option value="120">120s (High Latency)</option>
          <option value="custom">Custom...</option>
        </select>
        {isCustomMode && (
          <div style={{ display: 'flex', alignItems: 'center', gap: '4px', width: '90px' }}>
            <input
              type="number"
              min={1}
              max={600}
              disabled={disabled}
              value={currentVal}
              onChange={e => {
                const num = parseInt(e.target.value, 10) || 15;
                onChange(Math.max(1, Math.min(600, num)));
              }}
              style={{
                width: '60px',
                backgroundColor: 'var(--bg-primary)',
                border: '1px solid var(--border-color)',
                borderRadius: '4px',
                color: 'var(--text-primary)',
                padding: '5px 6px',
                fontSize: '11px',
                textAlign: 'center'
              }}
            />
            <span style={{ fontSize: '10px', color: 'var(--text-secondary)' }}>sec</span>
          </div>
        )}
      </div>
    </div>
  );
}

interface DiffItem {
  id: string;
  name: string;
  type: string;
  status: 'Identical' | 'OnlyInSource' | 'OnlyInTarget' | 'Different';
  sourceDdl: string;
  targetDdl: string;
  syncScript: string;
  rollbackScript?: string;
  riskLevel?: 'None' | 'Low' | 'Medium' | 'High';
  riskReasons?: string[];
}

export interface ComparisonTab {
  id: string;
  title: string;
  isCustomTitle?: boolean;
  comparisonFingerprint: string;
  plan: { id: string; hash: string; expiresAt: string; requiresRisk: boolean; warnings: string[] } | null;
  allowDataLoss: boolean;
  restoreSelection: boolean;
  hasSelection: boolean;
  preflightResult: PreflightResult | null;
  isCheckingPreflight: boolean;
  source: ConnectionConfig;
  target: ConnectionConfig;
  isComparing: boolean;
  diffItems: DiffItem[];
  selectedItemId: string | null;
  checkedIds: Record<string, boolean>;
  sourceVersion: string;
  targetVersion: string;
  sourceDatabases: string[];
  targetDatabases: string[];
  isLoadingSourceDbs: boolean;
  isLoadingTargetDbs: boolean;
  search: string;
  typeFilter: string;
  statusFilter: string;
  riskFilter: string;
  syncScript: string;
  rollbackScript: string;
  isGeneratingScript: boolean;
  scriptElapsed: number;
  isGeneratingRollback: boolean;
  isCopied: boolean;
  isRollbackCopied: boolean;
  activeSubTab: 'diff' | 'script' | 'rollback';
  compareStep: string;
  compareStepIndex: number;
  compareElapsed: number;
  testResult: { type: 'source' | 'target'; success: boolean; message: string } | null;
  isTestingConnection: 'source' | 'target' | null;
  showExecuteModal: boolean;
  typedDbConfirm: string;
  acknowledgedRisk: boolean;
  isExecuting: boolean;
  executionResult: {
    success: boolean;
    message: string;
    logs: string[];
    elapsedMs: number;
    batchesExecuted: number;
  } | null;
}

function createNewTab(id: string, name?: string): ComparisonTab {
  return {
    id,
    title: name || `Comparison ${id}`,
    isCustomTitle: false,
    plan: null, allowDataLoss: false,
    comparisonFingerprint: '', restoreSelection: false, hasSelection: false,
    preflightResult: null, isCheckingPreflight: false,
    source: {
      server: 'localhost',
      database: '',
      useSqlAuthentication: false,
      username: '',
      password: '',
      trustServerCertificate: false,
      encrypt: true,
      multiSubnetFailover: true,
      connectionTimeout: 15
    },
    target: {
      server: 'localhost',
      database: '',
      useSqlAuthentication: false,
      username: '',
      password: '',
      trustServerCertificate: false,
      encrypt: true,
      multiSubnetFailover: true,
      connectionTimeout: 15
    },
    isComparing: false,
    diffItems: [],
    selectedItemId: null,
    checkedIds: {},
    sourceVersion: '',
    targetVersion: '',
    sourceDatabases: [],
    targetDatabases: [],
    isLoadingSourceDbs: false,
    isLoadingTargetDbs: false,
    search: '',
    typeFilter: 'All',
    statusFilter: 'All',
    riskFilter: 'All',
    syncScript: '',
    rollbackScript: '',
    isGeneratingScript: false,
    scriptElapsed: 0,
    isGeneratingRollback: false,
    isCopied: false,
    isRollbackCopied: false,
    activeSubTab: 'diff',
    compareStep: '',
    compareStepIndex: 0,
    compareElapsed: 0,
    testResult: null,
    isTestingConnection: null,
    showExecuteModal: false,
    typedDbConfirm: '',
    acknowledgedRisk: false,
    isExecuting: false,
    executionResult: null
  };
}

export default function App() {
  // Multiple Comparison Sessions State
  const [tabs, setTabs] = useState<ComparisonTab[]>([createNewTab('1', 'Comparison 1')]);
  const [activeTabId, setActiveTabId] = useState<string>('1');
  const [editingTabTitleId, setEditingTabTitleId] = useState<string | null>(null);
  const [tempTabTitle, setTempTabTitle] = useState<string>('');
  const [projects, setProjects] = useState<ComparisonProject[]>([]);
  const [workspaceReady, setWorkspaceReady] = useState(false);
  const [storageNotice, setStorageNotice] = useState('');
  const workspaceWrites = useRef<Promise<unknown>>(Promise.resolve());
  const operationControllers = useRef<Record<string, AbortController>>({});
  const beginOperation = (id: string) => { operationControllers.current[id]?.abort(); const controller = new AbortController(); operationControllers.current[id] = controller; return controller; };
  const endOperation = (id: string, controller: AbortController) => { if (operationControllers.current[id] === controller) delete operationControllers.current[id]; };

  // Active comparison session resolver
  const activeSession = tabs.find(t => t.id === activeTabId) || tabs[0] || createNewTab('1');

  const updateTab = (tabId: string, updater: Partial<ComparisonTab> | ((prev: ComparisonTab) => Partial<ComparisonTab>)) => {
    setTabs(prev => prev.map(t => {
      if (t.id !== tabId) return t;
      const patch = typeof updater === 'function' ? updater(t) : updater;
      return { ...t, ...patch };
    }));
  };

  const updateActiveTab = (updater: Partial<ComparisonTab> | ((prev: ComparisonTab) => Partial<ComparisonTab>)) => {
    updateTab(activeSession.id, updater);
  };

  // State delegates for active comparison session
  const source = activeSession.source;
  const setSource = (val: ConnectionConfig | ((prev: ConnectionConfig) => ConnectionConfig)) => {
    updateActiveTab(t => ({ source: typeof val === 'function' ? val(t.source) : val, diffItems: [], comparisonFingerprint: '', syncScript: '', rollbackScript: '', plan: null, preflightResult: null, hasSelection: false, restoreSelection: false }));
  };

  const target = activeSession.target;
  const setTarget = (val: ConnectionConfig | ((prev: ConnectionConfig) => ConnectionConfig)) => {
    updateActiveTab(t => ({ target: typeof val === 'function' ? val(t.target) : val, diffItems: [], comparisonFingerprint: '', syncScript: '', rollbackScript: '', plan: null, preflightResult: null, hasSelection: false, restoreSelection: false }));
  };

  const isComparing = activeSession.isComparing;

  const diffItems = activeSession.diffItems;
  const setDiffItems = (val: DiffItem[] | ((prev: DiffItem[]) => DiffItem[])) => {
    updateActiveTab(t => ({ diffItems: typeof val === 'function' ? val(t.diffItems) : val }));
  };

  const selectedItem = activeSession.diffItems.find(i => i.id === activeSession.selectedItemId) || null;
  const setSelectedItem = (item: DiffItem | null) => updateActiveTab({ selectedItemId: item ? item.id : null });

  const checkedIds = activeSession.checkedIds;
  const setCheckedIds = (val: Record<string, boolean> | ((prev: Record<string, boolean>) => Record<string, boolean>)) => {
    updateActiveTab(t => ({ checkedIds: typeof val === 'function' ? val(t.checkedIds) : val, hasSelection: true, syncScript: '', rollbackScript: '', plan: null, preflightResult: null }));
  };

  const sourceVersion = activeSession.sourceVersion;
  const setSourceVersion = (val: string) => updateActiveTab({ sourceVersion: val });

  const targetVersion = activeSession.targetVersion;
  const setTargetVersion = (val: string) => updateActiveTab({ targetVersion: val });

  const sourceDatabases = activeSession.sourceDatabases;
  const setSourceDatabases = (val: string[] | ((prev: string[]) => string[])) => {
    updateActiveTab(t => ({ sourceDatabases: typeof val === 'function' ? val(t.sourceDatabases) : val }));
  };

  const targetDatabases = activeSession.targetDatabases;
  const setTargetDatabases = (val: string[] | ((prev: string[]) => string[])) => {
    updateActiveTab(t => ({ targetDatabases: typeof val === 'function' ? val(t.targetDatabases) : val }));
  };

  const isLoadingSourceDbs = activeSession.isLoadingSourceDbs;
  const setIsLoadingSourceDbs = (val: boolean) => updateActiveTab({ isLoadingSourceDbs: val });

  const isLoadingTargetDbs = activeSession.isLoadingTargetDbs;
  const setIsLoadingTargetDbs = (val: boolean) => updateActiveTab({ isLoadingTargetDbs: val });

  const search = activeSession.search;
  const setSearch = (val: string) => updateActiveTab({ search: val });

  const typeFilter = activeSession.typeFilter;
  const setTypeFilter = (val: string) => updateActiveTab({ typeFilter: val });

  const statusFilter = activeSession.statusFilter;
  const setStatusFilter = (val: string) => updateActiveTab({ statusFilter: val });

  const riskFilter = activeSession.riskFilter;
  const setRiskFilter = (val: string) => updateActiveTab({ riskFilter: val });

  const syncScript = activeSession.syncScript;
  const setSyncScript = (val: string) => updateActiveTab({ syncScript: val, preflightResult: null });

  const rollbackScript = activeSession.rollbackScript;
  const setRollbackScript = (val: string) => updateActiveTab({ rollbackScript: val, preflightResult: null });

  const isGeneratingScript = activeSession.isGeneratingScript;

  const isGeneratingRollback = activeSession.isGeneratingRollback;

  const isCopied = activeSession.isCopied;
  const setIsCopied = (val: boolean) => updateActiveTab({ isCopied: val });

  const isRollbackCopied = activeSession.isRollbackCopied;
  const setIsRollbackCopied = (val: boolean) => updateActiveTab({ isRollbackCopied: val });

  const activeTab = activeSession.activeSubTab;
  const setActiveTab = (val: 'diff' | 'script' | 'rollback') => updateActiveTab({ activeSubTab: val });

  const compareStep = activeSession.compareStep;
  const compareStepIndex = activeSession.compareStepIndex;
  const compareElapsed = activeSession.compareElapsed;

  const testResult = activeSession.testResult;
  const setTestResult = (val: { type: 'source' | 'target'; success: boolean; message: string } | null) => updateActiveTab({ testResult: val });

  const isTestingConnection = activeSession.isTestingConnection;
  const setIsTestingConnection = (val: 'source' | 'target' | null) => updateActiveTab({ isTestingConnection: val });

  const showExecuteModal = activeSession.showExecuteModal;
  const setShowExecuteModal = (val: boolean) => updateActiveTab({ showExecuteModal: val });

  const typedDbConfirm = activeSession.typedDbConfirm;
  const setTypedDbConfirm = (val: string) => updateActiveTab({ typedDbConfirm: val });

  const acknowledgedRisk = activeSession.acknowledgedRisk;
  const setAcknowledgedRisk = (val: boolean) => updateActiveTab({ acknowledgedRisk: val });

  const isExecuting = activeSession.isExecuting;
  const setIsExecuting = (val: boolean) => updateActiveTab({ isExecuting: val });

  const executionResult = activeSession.executionResult;
  const setExecutionResult = (val: any) => updateActiveTab({ executionResult: val });

  // Connection Profiles & Recents
  const [profiles, setProfiles] = useState<ConnectionProfile[]>([]);
  const [recents, setRecents] = useState<RecentConnection[]>([]);
  const [showSaveProfileModal, setShowSaveProfileModal] = useState<'source' | 'target' | null>(null);
  const [showManageProfilesModal, setShowManageProfilesModal] = useState(false);
  const [newProfileName, setNewProfileName] = useState('');
  const [rememberPassword, setRememberPassword] = useState(false);
  const [editRememberPassword, setEditRememberPassword] = useState(false);
  const [newProfileEnv, setNewProfileEnv] = useState<EnvironmentType>('Development');

  // Profile Editing States
  const [editingProfile, setEditingProfile] = useState<ConnectionProfile | null>(null);
  const [editProfileForm, setEditProfileForm] = useState<{
    name: string;
    environment: EnvironmentType;
    config: ConnectionConfig;
  }>({
    name: '',
    environment: 'Development',
    config: {
      server: '',
      database: '',
      useSqlAuthentication: false,
      username: '',
      password: '',
      trustServerCertificate: false,
      encrypt: true,
      multiSubnetFailover: true,
      connectionTimeout: 15
    }
  });
  const [isTestingEdit, setIsTestingEdit] = useState(false);
  const [editTestResult, setEditTestResult] = useState<{ success: boolean; message: string } | null>(null);
  const [showEditPassword, setShowEditPassword] = useState(false);
  const [isSavingEdit, setIsSavingEdit] = useState(false);

  // Export dropdown
  const [showExportMenu, setShowExportMenu] = useState(false);

  const sameConnection = (a: ConnectionConfig, b: ConnectionConfig) =>
    (a.provider || 'SqlServer') === (b.provider || 'SqlServer') && a.port === b.port && (a.authentication || 'Legacy') === (b.authentication || 'Legacy') && a.server === b.server && a.database === b.database && a.username === b.username && a.useSqlAuthentication === b.useSqlAuthentication;

  const projectFromTab = (tab: ComparisonTab): ComparisonProject => ({
    id: tab.id, name: tab.title,
    sourceProfileId: profiles.find(p => sameConnection(p.config, tab.source))?.id,
    targetProfileId: profiles.find(p => sameConnection(p.config, tab.target))?.id,
    source: withoutPassword(tab.source), target: withoutPassword(tab.target),
    selectedItemIds: Object.keys(tab.checkedIds).filter(id => tab.checkedIds[id]),
    hasSelection: tab.hasSelection, search: tab.search,
    typeFilter: tab.typeFilter, statusFilter: tab.statusFilter, riskFilter: tab.riskFilter
  });

  const tabFromProject = (project: ComparisonProject, availableProfiles: ConnectionProfile[], id: string): ComparisonTab => {
    const resolve = (config: ConnectionConfig, profileId?: string) => {
      const profile = availableProfiles.find(p => p.id === profileId && sameConnection(p.config, config));
      return { ...config, password: '', credentialProfileId: profile?.id || config.credentialProfileId };
    };
    return { ...createNewTab(id, project.name), isCustomTitle: true,
      source: resolve(project.source, project.sourceProfileId), target: resolve(project.target, project.targetProfileId),
      checkedIds: Object.fromEntries((project.selectedItemIds || []).map(id => [id, true])),
      hasSelection: project.hasSelection, restoreSelection: project.hasSelection,
      search: project.search || '', typeFilter: project.typeFilter || 'All',
      statusFilter: project.statusFilter || 'All', riskFilter: project.riskFilter || 'All'
    };
  };

  useEffect(() => {
    let disposed = false;
    const load = async () => {
      let loadedProfiles: ConnectionProfile[] = [];
      // Remove legacy plaintext browser passwords even when the backend is available.
      try {
        const legacy = JSON.parse(localStorage.getItem('sqldiff_profiles_v1') || '[]') as ConnectionProfile[];
        loadedProfiles = legacy.map(p => ({ ...p, rememberPassword: false, config: withoutPassword(p.config) }));
        localStorage.setItem('sqldiff_profiles_v1', JSON.stringify(loadedProfiles));
      } catch { try { localStorage.removeItem('sqldiff_profiles_v1'); } catch { /* Storage may be disabled. */ } }
      try {
        const response = await fetch('/api/profiles');
        if (!response.ok) throw new Error();
        const data = await response.json();
        loadedProfiles = data.profiles || [];
        if (!disposed) setRecents(data.recents || []);
      } catch {
        if (!disposed) setStorageNotice('Profiles could not be loaded. Browser fallback profiles contain no passwords.');
      }
      if (disposed) return;
      setProfiles(loadedProfiles);
      try {
        const data = await projectRequest();
        if (disposed || !data) return;
        setProjects(data.projects || []);
        if (data.workspace?.length) {
          const restored = data.workspace.map(p => tabFromProject(p, loadedProfiles, p.id));
          setTabs(restored);
          setActiveTabId(restored.some(t => t.id === data.activeTabId) ? data.activeTabId : restored[0].id);
        }
        setWorkspaceReady(true);
      } catch (error) { if (!disposed) setStorageNotice(String(error)); }
    };
    void load();
    return () => { disposed = true; };
  }, []);

  // Persist only reusable configuration, never results, executable scripts, or passwords.
  const workspaceJson = JSON.stringify({ tabs: tabs.map(projectFromTab), activeTabId });
  useEffect(() => {
    if (!workspaceReady) return;
    const timer = window.setTimeout(() => {
      workspaceWrites.current = workspaceWrites.current.catch(() => {}).then(() =>
        projectRequest('/workspace', 'PUT', JSON.parse(workspaceJson))
      ).catch(error => setStorageNotice(String(error)));
    }, 500);
    return () => window.clearTimeout(timer);
  }, [workspaceJson, workspaceReady]);

  const saveProject = async (name: string) => {
    const existing = projects.find(p => p.name.toLowerCase() === name.toLowerCase());
    if (existing && !window.confirm(`Replace project "${existing.name}"?`)) return;
    const data = await projectRequest('', 'POST', { ...projectFromTab(activeSession), id: existing?.id || crypto.randomUUID(), name });
    if (data) setProjects(data.projects);
  };
  const openProject = (project: ComparisonProject) => {
    const id = crypto.randomUUID();
    setTabs(previous => [...previous, tabFromProject(project, profiles, id)]);
    setActiveTabId(id);
  };
  const deleteProject = async (id: string) => {
    const data = await projectRequest('/' + encodeURIComponent(id), 'DELETE');
    if (data) setProjects(data.projects);
  };

  const saveProfile = async (type: 'source' | 'target') => {
    if (!newProfileName.trim()) {
      alert("Please enter a profile name.");
      return;
    }
    const configToSave = type === 'source' ? source : target;
    const newProfile: ConnectionProfile = {
      id: 'prof_' + Date.now(),
      name: newProfileName.trim(),
      rememberPassword,
      environment: newProfileEnv,
      config: { 
        ...configToSave,
        password: rememberPassword ? configToSave.password : '',
        connectionTimeout: configToSave.connectionTimeout || 15
      },
      updatedAt: new Date().toISOString()
    };

    try {
      const res = await fetch('/api/profiles', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(newProfile)
      });
      if (res.ok) {
        const updatedList = await res.json();
        setProfiles(updatedList);
        setShowSaveProfileModal(null);
        setNewProfileName('');
        return;
      }
    } catch {
      // Fallback to local storage if API call fails
    }

    setStorageNotice('Profile saved in browser fallback without its password. Protected profile storage is unavailable.');
    const updated = [...profiles.filter(p => p.name.toLowerCase() !== newProfile.name.toLowerCase()), newProfile];
    setProfiles(updated);
    localStorage.setItem('sqldiff_profiles_v1', JSON.stringify(updated.map(p => ({ ...p, rememberPassword: false, config: withoutPassword(p.config) }))));
    setShowSaveProfileModal(null);
    setNewProfileName('');
  };

  const startEditingProfile = (profile: ConnectionProfile) => {
    setEditRememberPassword(profile.rememberPassword ?? false);
    setEditingProfile(profile);
    setEditProfileForm({
      name: profile.name,
      environment: profile.environment,
      config: {
        provider: profile.config.provider,
        port: profile.config.port,
        authentication: profile.config.authentication,
        server: profile.config.server,
        database: profile.config.database,
        useSqlAuthentication: profile.config.useSqlAuthentication,
        username: profile.config.username,
        password: '',
        credentialProfileId: profile.config.credentialProfileId,
        trustServerCertificate: profile.config.trustServerCertificate,
        encrypt: profile.config.encrypt,
        multiSubnetFailover: profile.config.multiSubnetFailover,
        connectionTimeout: profile.config.connectionTimeout || 15
      }
    });
    setEditTestResult(null);
    setShowEditPassword(false);
  };

  const testEditConnection = async () => {
    setIsTestingEdit(true);
    setEditTestResult(null);
    try {
      const res = await fetch('/api/diff/connect-test', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(editProfileForm.config)
      });
      const data = await res.json();
      setEditTestResult({ success: data.success, message: data.message });
    } catch (err: any) {
      setEditTestResult({ success: false, message: `Failed to test connection: ${err.message}` });
    } finally {
      setIsTestingEdit(false);
    }
  };

  const saveEditedProfile = async () => {
    if (!editingProfile) return;
    if (!editProfileForm.name.trim()) {
      alert("Please enter a profile name.");
      return;
    }

    setIsSavingEdit(true);
    const updated: ConnectionProfile = {
      id: editingProfile.id,
      rememberPassword: editRememberPassword,
      name: editProfileForm.name.trim(),
      environment: editProfileForm.environment,
      config: { ...editProfileForm.config, password: editRememberPassword ? editProfileForm.config.password : '' },
      updatedAt: new Date().toISOString()
    };

    try {
      const res = await fetch('/api/profiles', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(updated)
      });
      if (res.ok) {
        const updatedList = await res.json();
        setProfiles(updatedList);
        setEditingProfile(null);
        return;
      }
    } catch {
      // Fallback
    } finally {
      setIsSavingEdit(false);
    }

    setStorageNotice('Profile saved in browser fallback without its password. Protected profile storage is unavailable.');
    const updatedList = profiles.map(p => p.id === updated.id ? updated : p);
    setProfiles(updatedList);
    localStorage.setItem('sqldiff_profiles_v1', JSON.stringify(updatedList.map(p => ({ ...p, rememberPassword: false, config: withoutPassword(p.config) }))));
    setEditingProfile(null);
  };

  const deleteProfile = async (id: string) => {
    try {
      const res = await fetch(`/api/profiles/${encodeURIComponent(id)}`, {
        method: 'DELETE'
      });
      if (res.ok) {
        const updatedList = await res.json();
        setProfiles(updatedList);
        return;
      }
    } catch {
      // Fallback
    }

    const updated = profiles.filter(p => p.id !== id);
    setProfiles(updated);
    localStorage.setItem('sqldiff_profiles_v1', JSON.stringify(updated.map(p => ({ ...p, rememberPassword: false, config: withoutPassword(p.config) }))));
  };

  const applyProfile = (profile: ConnectionProfile, type: 'source' | 'target') => {
    const configWithTimeout = {
      ...profile.config,
      credentialProfileId: profile.id,
      connectionTimeout: profile.config.connectionTimeout || 15
    };
    if (type === 'source') {
      setSource(configWithTimeout);
    } else {
      setTarget(configWithTimeout);
    }
  };

  const recordRecent = async (config: ConnectionConfig) => {
    if (!config.server || !config.database) return;
    const entry: RecentConnection = {
      provider: config.provider, port: config.port,
      server: config.server,
      database: config.database,
      useSqlAuthentication: config.useSqlAuthentication,
      username: config.username,
      lastUsed: new Date().toISOString()
    };

    try {
      const res = await fetch('/api/profiles/recents', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(entry)
      });
      if (res.ok) {
        const updatedRecents = await res.json();
        setRecents(updatedRecents);
        return;
      }
    } catch {
      // Fallback
    }

    const filtered = recents.filter(r => !(r.server === entry.server && r.database === entry.database));
    const updated = [entry, ...filtered].slice(0, 8); // Keep top 8
    setRecents(updated);
    localStorage.setItem('sqldiff_recents_v1', JSON.stringify(updated));
  };


  const swapSourceAndTarget = () => {
    setSource(target);
    setTarget(source);
    setSourceDatabases(targetDatabases);
    setTargetDatabases(sourceDatabases);
    setDiffItems([]);
    setSelectedItem(null);
    setCheckedIds({});
    setSyncScript('');
    setRollbackScript('');
    setTestResult(null);
    setSourceVersion(targetVersion);
    setTargetVersion(sourceVersion);
  };

  const fetchDatabases = async (type: 'source' | 'target') => {
    const config = type === 'source' ? source : target;
    if (!config.server) {
      alert("Please specify the SQL Server address first.");
      return;
    }
    if (type === 'source') setIsLoadingSourceDbs(true);
    else setIsLoadingTargetDbs(true);

    try {
      const response = await fetch('/api/diff/databases', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(config)
      });
      if (!response.ok) {
        const errData = await response.json();
        throw new Error(errData.message || "Failed to load databases");
      }
      const data = await response.json();
      if (type === 'source') {
        setSourceDatabases(data);
        if (data.length > 0 && !data.includes(source.database)) {
          setSource(prev => ({ ...prev, database: data[0] }));
        }
      } else {
        setTargetDatabases(data);
        if (data.length > 0 && !data.includes(target.database)) {
          setTarget(prev => ({ ...prev, database: data[0] }));
        }
      }
    } catch (err: any) {
      alert(`Error loading databases: ${err.message}`);
    } finally {
      if (type === 'source') setIsLoadingSourceDbs(false);
      else setIsLoadingTargetDbs(false);
    }
  };

  // Multiple Comparison Tab Actions
  const addNewTab = () => {
    const nextId = String(Date.now());
    const nextIndex = tabs.length + 1;
    const newTab: ComparisonTab = {
      ...createNewTab(nextId, `Comparison ${nextIndex}`),
      // Conveniently inherit server and credentials from active tab to save typing
      source: {
        ...activeSession.source,
        database: ''
      },
      target: {
        ...activeSession.target,
        database: ''
      },
      sourceDatabases: [...activeSession.sourceDatabases],
      targetDatabases: [...activeSession.targetDatabases]
    };
    setTabs(prev => [...prev, newTab]);
    setActiveTabId(nextId);
  };

  const closeTab = (tabIdToClose: string, e?: React.MouseEvent) => {
    if (e) e.stopPropagation();
    if (tabs.find(t => t.id === tabIdToClose)?.isExecuting) { alert('Wait for execution to finish, or cancel it and review deployment history before closing this tab.'); return; }
    operationControllers.current[tabIdToClose]?.abort();
    if (tabs.length <= 1) {
      // If only 1 tab remains, reset it
      const reset = createNewTab('1', 'Comparison 1');
      setTabs([reset]);
      setActiveTabId('1');
      return;
    }
    const idx = tabs.findIndex(t => t.id === tabIdToClose);
    const newTabs = tabs.filter(t => t.id !== tabIdToClose);
    setTabs(newTabs);
    if (activeTabId === tabIdToClose) {
      const newActiveIndex = Math.max(0, idx - 1);
      setActiveTabId(newTabs[newActiveIndex].id);
    }
  };

  const startRenameTab = (tab: ComparisonTab, e?: React.MouseEvent) => {
    if (e) e.stopPropagation();
    setEditingTabTitleId(tab.id);
    setTempTabTitle(tab.title);
  };

  const saveRenameTab = (tabId: string) => {
    if (tempTabTitle.trim()) {
      updateTab(tabId, { title: tempTabTitle.trim(), isCustomTitle: true });
    }
    setEditingTabTitleId(null);
  };

  // Keyboard shortcuts: Ctrl+T for new tab, Ctrl+W for close tab
  useEffect(() => {
    const handleKeyDown = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 't') {
        e.preventDefault();
        addNewTab();
      } else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'w') {
        if (tabs.length > 1) {
          e.preventDefault();
          closeTab(activeTabId);
        }
      }
    };
    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [tabs, activeTabId]);

  // Multi-tab Comparison & Script Generation Progress Timer (runs in parallel across any active tabs)
  useEffect(() => {
    const hasActive = tabs.some(t => t.isComparing || t.isGeneratingScript);
    if (!hasActive) return;

    const interval = setInterval(() => {
      setTabs(prevTabs => prevTabs.map(tab => {
        if (!tab.isComparing && !tab.isGeneratingScript) return tab;
        const elapsed = tab.isComparing ? tab.compareElapsed + 1 : tab.compareElapsed;
        const scriptElapsed = tab.isGeneratingScript ? tab.scriptElapsed + 1 : tab.scriptElapsed;
        const step = tab.isComparing ? 'Microsoft DacFx is reading and comparing database schemas...' : tab.compareStep;
        const stepIdx = tab.isComparing ? Math.min(4, Math.floor(elapsed / 3)) : tab.compareStepIndex;

        return {
          ...tab,
          compareElapsed: elapsed,
          scriptElapsed,
          compareStep: step,
          compareStepIndex: stepIdx
        };
      }));
    }, 1000);

    return () => clearInterval(interval);
  }, [tabs]);

  const testConnection = async (type: 'source' | 'target') => {
    const config = type === 'source' ? source : target;
    setIsTestingConnection(type);
    setTestResult(null);
    try {
      const response = await fetch('/api/diff/connect-test', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(config)
      });
      const data = await response.json();
      setTestResult({ type, success: data.success, message: data.message });
      if (data.success) {
        recordRecent(config);
      }
    } catch (err: any) {
      setTestResult({ type, success: false, message: `Failed to contact API: ${err.message}` });
    } finally {
      setIsTestingConnection(null);
    }
  };

  const runComparison = async (tabIdToCompare?: string | React.MouseEvent) => {
    const currentTabId = typeof tabIdToCompare === 'string' ? tabIdToCompare : activeTabId;
    const currentTab = tabs.find(t => t.id === currentTabId);
    if (!currentTab) return;

    if (!currentTab.source.database || !currentTab.target.database) {
      alert("Please specify database names for both Source and Target.");
      return;
    }

    const controller = beginOperation(currentTabId);
    updateTab(currentTabId, {
      isComparing: true,
      diffItems: [], comparisonFingerprint: '', plan: null, preflightResult: null,
      selectedItemId: null,
      syncScript: '',
      rollbackScript: '',
      compareElapsed: 0,
      compareStepIndex: 0,
      compareStep: `Connecting to Source SQL Server (${currentTab.source.server})...`
    });

    recordRecent(currentTab.source);
    recordRecent(currentTab.target);

    try {
      const response = await fetch('/api/diff/compare', {
        signal: controller.signal,
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ source: currentTab.source, target: currentTab.target })
      });
      if (!response.ok) {
        const errorData = await response.json();
        throw new Error(errorData.message || "Comparison failed");
      }
      const data = await response.json();

      const initialChecked: Record<string, boolean> = {};
      (data.diffItems || []).forEach((item: DiffItem) => {
        if (item.status !== 'Identical' && (!currentTab.restoreSelection || currentTab.checkedIds[item.id])) {
          initialChecked[item.id] = true;
        }
      });

      updateTab(currentTabId, current => current.source === currentTab.source && current.target === currentTab.target ? {
        comparisonFingerprint: data.fingerprint || '', restoreSelection: false, hasSelection: true,
        diffItems: data.diffItems || [],
        sourceVersion: data.sourceVersion || '',
        targetVersion: data.targetVersion || '',
        checkedIds: initialChecked,
        isComparing: false
      } : { isComparing: false });
    } catch (err: any) {
      alert(err.message);
      updateTab(currentTabId, { isComparing: false });
    } finally { endOperation(currentTabId, controller); }
  };

  const generateSyncScript = async () => {
    const tab = activeSession;
    const controller = beginOperation(tab.id);
    updateTab(tab.id, { isGeneratingScript: true, scriptElapsed: 0, plan: null });
    try {
      const response = await fetch('/api/diff/sync-script', {
        signal: controller.signal,
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ source: tab.source, target: tab.target, selectedItemIds: tab.diffItems.filter(item => tab.checkedIds[item.id]).map(i => i.id), comparisonFingerprint: tab.comparisonFingerprint, allowDataLoss: tab.allowDataLoss })
      });
      const data = await response.json();
      if (!response.ok || !data.success) throw new Error(data.message || 'Script generation failed');
      updateTab(tab.id, current => current.source === tab.source && current.target === tab.target && current.checkedIds === tab.checkedIds && current.comparisonFingerprint === tab.comparisonFingerprint
        ? { syncScript: data.consolidatedScript, rollbackScript: data.rollbackScript || '', plan: { id: data.planId, hash: data.scriptHash, expiresAt: data.expiresAt, requiresRisk: data.requiresRiskAcknowledgment, warnings: data.warnings || [] }, checkedIds: Object.fromEntries(data.includedItemIds.map((id: string) => [id, true])), activeSubTab: 'script', preflightResult: null } : {});
    } catch (error) { alert(String(error)); }
    finally { endOperation(tab.id, controller); updateTab(tab.id, { isGeneratingScript: false }); }
  };

  const generateRollbackScript = async () => {
    setRollbackScript('-- Recovery guide\n-- 1. Preserve deployment history and determine the current database state.\n-- 2. Restore the approved database backup when data must be recovered.\n-- 3. For schema-only recovery, compare the approved previous schema to the current target.\n-- 4. Generate and approve a new deployment plan.\n-- Reverse schema changes cannot restore deleted data.');
    setActiveTab('rollback');
  };

  const runPreflight = async () => {
    const tab = activeSession;
    if (!tab.plan) return;
    const controller = beginOperation(tab.id);
    updateTab(tab.id, { isCheckingPreflight: true, preflightResult: null });
    try {
      const response = await fetch('/api/diff/preflight', { signal: controller.signal, method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ planId: tab.plan.id }) });
      const data = await response.json();
      if (!response.ok) throw new Error(data.message || 'Preflight failed');
      updateTab(tab.id, current => current.source === tab.source && current.target === tab.target && current.checkedIds === tab.checkedIds && current.syncScript === tab.syncScript ? { preflightResult: data } : {});
    } catch (error) {
      updateTab(tab.id, { preflightResult: { canExecute: false, fingerprint: '', issues: [{ objectName: 'Preflight', severity: 'Blocker', message: String(error) }] } });
    } finally { endOperation(tab.id, controller); updateTab(tab.id, { isCheckingPreflight: false }); }
  };

  const executeMigration = async () => {
    const scriptToRun = activeTab === 'rollback' ? rollbackScript : syncScript;
    if (!scriptToRun || !activeSession.plan || activeTab === 'rollback') {
      alert("No script available to execute.");
      return;
    }

    const executionTab = activeSession;
    const controller = beginOperation(executionTab.id);
    setIsExecuting(true);
    setExecutionResult(null);

    try {
      const response = await fetch('/api/diff/execute-sync', {
        signal: controller.signal,
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ planId: activeSession.plan.id, scriptHash: activeSession.plan.hash, script: scriptToRun, targetDatabaseConfirmation: typedDbConfirm, acknowledgeRisk: acknowledgedRisk })
      });
      const data = await response.json();
      if (!response.ok) throw new Error(data.message || 'Execution failed');
      setExecutionResult({
        success: data.success,
        message: data.message,
        logs: data.logs || [],
        elapsedMs: data.elapsedMilliseconds || 0,
        batchesExecuted: data.batchesExecuted || 0
      });
    } catch (err: any) {
      setExecutionResult({
        success: false,
        message: err.name === 'AbortError' ? 'Execution cancelled. Review deployment history and database state before retrying.' : `Execution failed: ${err.message}`,
        logs: [`[FATAL] ${err.message}`],
        elapsedMs: 0,
        batchesExecuted: 0
      });
    } finally {
      endOperation(executionTab.id, controller);
      updateTab(executionTab.id, { isExecuting: false, plan: null });
    }
  };

  const copyToClipboard = (text: string, isRollback: boolean = false) => {
    navigator.clipboard.writeText(text);
    if (isRollback) {
      setIsRollbackCopied(true);
      setTimeout(() => setIsRollbackCopied(false), 2000);
    } else {
      setIsCopied(true);
      setTimeout(() => setIsCopied(false), 2000);
    }
  };

  const saveScriptToFile = (text: string, filenamePrefix: string) => {
    downloadFile(
      `${filenamePrefix}_${target.database || 'database'}_${new Date().toISOString().slice(0, 10)}.sql`,
      text,
      'text/plain;charset=utf-8'
    );
  };

  const exportReport = (format: 'html' | 'markdown' | 'csv' | 'json') => {
    setShowExportMenu(false);
    const meta = {
      sourceServer: source.server,
      sourceDatabase: source.database,
      sourceVersion,
      targetServer: target.server,
      targetDatabase: target.database,
      targetVersion,
      generatedAt: new Date().toLocaleString()
    };
    const reportItems: DiffReportItem[] = diffItems.map(item => ({
      ...item,
      riskLevel: item.riskLevel,
      riskReasons: item.riskReasons
    }));

    const dateStr = new Date().toISOString().slice(0, 10);
    const dbName = target.database || 'database';

    switch (format) {
      case 'html':
        downloadFile(`SQLDiff_Report_${dbName}_${dateStr}.html`, generateHtmlReport(meta, reportItems), 'text/html;charset=utf-8');
        break;
      case 'markdown':
        downloadFile(`SQLDiff_Report_${dbName}_${dateStr}.md`, generateMarkdownReport(meta, reportItems), 'text/markdown;charset=utf-8');
        break;
      case 'csv':
        downloadFile(`SQLDiff_Report_${dbName}_${dateStr}.csv`, generateCsvReport(reportItems), 'text/csv;charset=utf-8');
        break;
      case 'json':
        downloadFile(`SQLDiff_Report_${dbName}_${dateStr}.json`, generateJsonReport(meta, reportItems), 'application/json;charset=utf-8');
        break;
    }
  };

  const toggleCheck = (id: string) => {
    setCheckedIds(prev => ({ ...prev, [id]: !prev[id] }));
  };

  const toggleAll = () => {
    const allChecked = Object.values(checkedIds).filter(Boolean).length === diffItems.filter(i => i.status !== 'Identical').length;
    const nextChecked: Record<string, boolean> = {};
    if (!allChecked) {
      diffItems.forEach(item => {
        if (item.status !== 'Identical') {
          nextChecked[item.id] = true;
        }
      });
    }
    setCheckedIds(nextChecked);
  };

  const filteredItems = diffItems.filter(item => {
    const matchesSearch = item.name.toLowerCase().includes(search.toLowerCase());
    const matchesType = typeFilter === 'All' || item.type === typeFilter;
    const matchesStatus = statusFilter === 'All' || item.status === statusFilter;
    const matchesRisk = riskFilter === 'All' || item.riskLevel === riskFilter;
    return matchesSearch && matchesType && matchesStatus && matchesRisk;
  });

  // Calculate risk statistics for checked items
  const checkedItems = diffItems.filter(i => checkedIds[i.id]);
  const highRiskCount = checkedItems.filter(i => i.riskLevel === 'High').length;
  const mediumRiskCount = checkedItems.filter(i => i.riskLevel === 'Medium').length;
  const lowRiskCount = checkedItems.filter(i => i.riskLevel === 'Low').length;
  const needsRiskAcknowledgment = activeSession.plan?.requiresRisk || highRiskCount > 0;
  const executionDisabled = !activeSession.plan || isExecuting || activeSession.isCheckingPreflight || activeSession.preflightResult?.canExecute === false || typedDbConfirm !== target.database || (needsRiskAcknowledgment && !acknowledgedRisk);

  return (
    <div style={{ display: 'flex', flexDirection: 'column', height: '100%', width: '100%' }}>
      {/* Top Header Bar */}
      <header style={{
        height: '56px',
        backgroundColor: 'var(--bg-secondary)',
        borderBottom: '1px solid var(--border-color)',
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'space-between',
        padding: '0 20px',
        flexShrink: 0
      }}>
        <div style={{ display: 'flex', alignItems: 'center', gap: '10px' }}>
          <Database size={24} color="var(--accent-color)" />
          <span style={{ fontSize: '18px', fontWeight: 'bold', letterSpacing: '0.5px' }}>SQLDiff Desktop</span>
          <span style={{ fontSize: '12px', color: 'var(--text-secondary)', border: '1px solid var(--border-color)', padding: '2px 6px', borderRadius: '4px', marginLeft: '5px' }}>v2.1 internal preview</span>
        </div>
        
        <div style={{ display: 'flex', alignItems: 'center', gap: '12px' }}>
          <LicenseNotices />
          <DeploymentHistory />
          <SchemaDiagram source={source} target={target} />
          <MigrationManager source={source} target={target} />
          <ProjectManager projects={projects} disabled={!workspaceReady || isComparing || isExecuting} onSave={saveProject} onOpen={openProject} onDelete={deleteProject} />
          {(isComparing || isGeneratingScript || isExecuting || activeSession.isCheckingPreflight) && <button style={smallActionButtonStyle} onClick={() => operationControllers.current[activeSession.id]?.abort()}>Cancel operation</button>}
          {/* Export Report Menu */}
          <div style={{ position: 'relative' }}>
            <button
              onClick={() => setShowExportMenu(!showExportMenu)}
              disabled={diffItems.length === 0}
              style={{
                display: 'flex',
                alignItems: 'center',
                gap: '6px',
                backgroundColor: 'var(--bg-tertiary)',
                border: '1px solid var(--border-color)',
                color: 'var(--text-primary)',
                padding: '8px 14px',
                borderRadius: '4px',
                fontWeight: '600',
                cursor: diffItems.length === 0 ? 'not-allowed' : 'pointer',
                opacity: diffItems.length === 0 ? 0.5 : 1
              }}
            >
              <Download size={14} />
              Export Report
              <ChevronDown size={12} />
            </button>
            {showExportMenu && (
              <div style={{
                position: 'absolute',
                right: 0,
                top: '100%',
                marginTop: '4px',
                backgroundColor: 'var(--bg-secondary)',
                border: '1px solid var(--border-color)',
                borderRadius: '6px',
                boxShadow: '0 4px 12px rgba(0,0,0,0.3)',
                zIndex: 100,
                width: '180px',
                overflow: 'hidden'
              }}>
                <button onClick={() => exportReport('html')} style={dropdownItemStyle}>HTML Report (.html)</button>
                <button onClick={() => exportReport('markdown')} style={dropdownItemStyle}>Markdown (.md)</button>
                <button onClick={() => exportReport('csv')} style={dropdownItemStyle}>CSV Summary (.csv)</button>
                <button onClick={() => exportReport('json')} style={dropdownItemStyle}>JSON Schema (.json)</button>
              </div>
            )}
          </div>

          <button 
            onClick={runComparison} 
            disabled={isComparing || isExecuting}
            style={{
              display: 'flex',
              alignItems: 'center',
              gap: '8px',
              backgroundColor: 'var(--accent-color)',
              color: '#000',
              border: 'none',
              padding: '8px 16px',
              borderRadius: '4px',
              fontWeight: '600',
              cursor: 'pointer',
              transition: 'background-color 0.2s'
            }}
          >
            {isComparing ? <RefreshCw size={16} className="spin" /> : <Play size={16} />}
            {isComparing ? 'Comparing...' : 'Compare Schemas'}
          </button>
        </div>
      </header>

      {storageNotice && <div role="status" style={{ padding: '8px 20px', background: 'var(--bg-tertiary)', fontSize: 12 }}>{storageNotice}<button onClick={() => setStorageNotice('')} style={{ ...smallActionButtonStyle, marginLeft: 12 }}>Dismiss</button></div>}
      {/* Multi-Tab Comparison Bar */}
      <div style={{
        backgroundColor: '#12151b',
        borderBottom: '1px solid var(--border-color)',
        display: 'flex',
        alignItems: 'center',
        padding: '0 12px',
        overflowX: 'auto',
        scrollbarWidth: 'thin',
        gap: '4px',
        height: '38px',
        userSelect: 'none',
        flexShrink: 0
      }}>
        {tabs.map((tab) => {
          const isActive = tab.id === activeTabId;
          const isComparingTab = tab.isComparing;
          const diffCount = tab.diffItems.filter(i => i.status !== 'Identical').length;
          const displayTitle = tab.isCustomTitle ? tab.title : (
            tab.source.database && tab.target.database 
              ? `${tab.source.database} âž” ${tab.target.database}` 
              : (tab.source.database ? `${tab.source.database}` : tab.title)
          );

          return (
            <div
              key={tab.id}
              onClick={() => setActiveTabId(tab.id)}
              style={{
                display: 'flex',
                alignItems: 'center',
                gap: '8px',
                padding: '6px 12px',
                fontSize: '12px',
                fontWeight: isActive ? '600' : '400',
                color: isActive ? 'var(--text-primary)' : 'var(--text-secondary)',
                backgroundColor: isActive ? 'var(--bg-primary)' : 'transparent',
                borderTop: isActive ? '2px solid var(--accent-color)' : '2px solid transparent',
                borderRight: '1px solid var(--border-color)',
                borderLeft: '1px solid var(--border-color)',
                borderRadius: '4px 4px 0 0',
                cursor: 'pointer',
                transition: 'all 0.15s ease',
                minWidth: '120px',
                maxWidth: '240px'
              }}
              onMouseEnter={(e) => {
                if (!isActive) {
                  e.currentTarget.style.backgroundColor = 'rgba(255,255,255,0.03)';
                  e.currentTarget.style.color = 'var(--text-primary)';
                }
              }}
              onMouseLeave={(e) => {
                if (!isActive) {
                  e.currentTarget.style.backgroundColor = 'transparent';
                  e.currentTarget.style.color = 'var(--text-secondary)';
                }
              }}
            >
              {/* Tab Icon / Spinner */}
              {isComparingTab ? (
                <RefreshCw size={13} className="spin" style={{ color: 'var(--accent-color)', flexShrink: 0 }} />
              ) : (
                <Database size={13} style={{ color: isActive ? 'var(--accent-color)' : 'var(--text-secondary)', flexShrink: 0 }} />
              )}

              {/* Tab Name (Editable on Double-Click) */}
              {editingTabTitleId === tab.id ? (
                <input
                  autoFocus
                  value={tempTabTitle}
                  onChange={(e) => setTempTabTitle(e.target.value)}
                  onBlur={() => saveRenameTab(tab.id)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') saveRenameTab(tab.id);
                    if (e.key === 'Escape') setEditingTabTitleId(null);
                  }}
                  onClick={(e) => e.stopPropagation()}
                  style={{
                    backgroundColor: '#000',
                    color: '#fff',
                    border: '1px solid var(--accent-color)',
                    borderRadius: '3px',
                    padding: '1px 6px',
                    fontSize: '12px',
                    width: '120px',
                    outline: 'none'
                  }}
                />
              ) : (
                <span
                  onDoubleClick={(e) => startRenameTab(tab, e)}
                  title="Double-click to rename tab"
                  style={{
                    overflow: 'hidden',
                    textOverflow: 'ellipsis',
                    whiteSpace: 'nowrap',
                    flex: 1
                  }}
                >
                  {displayTitle}
                </span>
              )}

              {/* Diffs badge */}
              {tab.diffItems.length > 0 && !isComparingTab && (
                <span style={{
                  fontSize: '10px',
                  fontWeight: '700',
                  padding: '1px 5px',
                  borderRadius: '8px',
                  backgroundColor: diffCount > 0 ? 'rgba(234, 179, 8, 0.15)' : 'rgba(34, 197, 94, 0.15)',
                  color: diffCount > 0 ? 'var(--warning-color)' : 'var(--success-color)',
                  flexShrink: 0
                }}>
                  {diffCount > 0 ? diffCount : 'âœ“'}
                </span>
              )}

              {/* Active comparing timer badge */}
              {isComparingTab && (
                <span style={{ fontSize: '10px', color: 'var(--accent-color)', fontStyle: 'italic', flexShrink: 0 }}>
                  {tab.compareElapsed}s
                </span>
              )}

              {/* Close Tab Button */}
              <button
                onClick={(e) => closeTab(tab.id, e)}
                title="Close tab (Ctrl+W)"
                style={{
                  display: 'flex',
                  alignItems: 'center',
                  justifyContent: 'center',
                  background: 'transparent',
                  border: 'none',
                  borderRadius: '3px',
                  color: 'var(--text-secondary)',
                  padding: '2px',
                  cursor: 'pointer',
                  opacity: 0.6,
                  transition: 'all 0.15s ease',
                  flexShrink: 0
                }}
                onMouseEnter={(e) => {
                  e.currentTarget.style.backgroundColor = 'rgba(239, 68, 68, 0.2)';
                  e.currentTarget.style.color = '#ef4444';
                  e.currentTarget.style.opacity = '1';
                }}
                onMouseLeave={(e) => {
                  e.currentTarget.style.backgroundColor = 'transparent';
                  e.currentTarget.style.color = 'var(--text-secondary)';
                  e.currentTarget.style.opacity = '0.6';
                }}
              >
                <X size={12} />
              </button>
            </div>
          );
        })}

        {/* Add Tab Button */}
        <button
          onClick={addNewTab}
          title="New comparison session (Ctrl+T)"
          style={{
            display: 'flex',
            alignItems: 'center',
            gap: '5px',
            background: 'transparent',
            border: '1px dashed var(--border-color)',
            borderRadius: '4px',
            color: 'var(--text-secondary)',
            padding: '4px 10px',
            fontSize: '11px',
            cursor: 'pointer',
            transition: 'all 0.15s ease',
            marginLeft: '4px',
            flexShrink: 0
          }}
          onMouseEnter={(e) => {
            e.currentTarget.style.borderColor = 'var(--accent-color)';
            e.currentTarget.style.color = 'var(--accent-color)';
            e.currentTarget.style.backgroundColor = 'rgba(255,255,255,0.03)';
          }}
          onMouseLeave={(e) => {
            e.currentTarget.style.borderColor = 'var(--border-color)';
            e.currentTarget.style.color = 'var(--text-secondary)';
            e.currentTarget.style.backgroundColor = 'transparent';
          }}
        >
          <Plus size={13} />
          <span>New Tab</span>
        </button>

        {/* Tabs count and keyboard shortcut tip */}
        <div style={{
          marginLeft: 'auto',
          display: 'flex',
          alignItems: 'center',
          gap: '10px',
          paddingRight: '6px',
          fontSize: '11px',
          color: 'var(--text-secondary)',
          opacity: 0.7
        }}>
          <span>{tabs.length} {tabs.length === 1 ? 'tab' : 'tabs'}</span>
          <span style={{
            fontSize: '10px',
            backgroundColor: 'rgba(255,255,255,0.06)',
            padding: '2px 5px',
            borderRadius: '3px'
          }}>
            Ctrl+T
          </span>
        </div>
      </div>

      {/* Active Comparison Progress Banner */}
      {isComparing && (
        <div style={{
          backgroundColor: '#111827',
          borderBottom: '1px solid var(--accent-color)',
          padding: '10px 24px',
          display: 'flex',
          flexDirection: 'column',
          gap: '8px',
          boxShadow: '0 4px 16px rgba(0,0,0,0.5)',
          zIndex: 50
        }}>
          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
            <div style={{ display: 'flex', alignItems: 'center', gap: '10px' }}>
              <RefreshCw size={15} className="spin" color="var(--accent-color)" />
              <span style={{ fontWeight: '600', fontSize: '13px', color: 'var(--text-primary)' }}>
                Comparing Schemas: <span style={{ color: 'var(--accent-color)' }}>{source.server} [{source.database || 'master'}]</span> âž” <span style={{ color: 'var(--warning-color)' }}>{target.server} [{target.database || 'master'}]</span>
              </span>
            </div>
            <div style={{ display: 'flex', alignItems: 'center', gap: '16px', fontSize: '12px' }}>
              <span style={{ color: 'var(--accent-color)', display: 'flex', alignItems: 'center', gap: '5px', fontWeight: 'bold' }}>
                <Clock size={13} /> {compareElapsed < 10 ? `00:0${compareElapsed}` : `00:${compareElapsed}`} elapsed
              </span>
              <span style={{ color: 'var(--text-secondary)', fontSize: '11px' }}>
                (Timeouts: {source.connectionTimeout || 15}s / {target.connectionTimeout || 15}s)
              </span>
            </div>
          </div>

          {/* Stepper stages */}
          <div style={{ display: 'flex', alignItems: 'center', gap: '12px', fontSize: '11px' }}>
            <div style={{
              display: 'flex', alignItems: 'center', gap: '6px',
              color: compareStepIndex >= 2 ? 'var(--success-color)' : 'var(--accent-color)',
              fontWeight: compareStepIndex < 2 ? 'bold' : 'normal'
            }}>
              {compareStepIndex >= 2 ? <CheckCircle2 size={13} /> : <Activity size={13} className="pulse" />}
              <span>1. Source DB Schema</span>
            </div>
            <span style={{ color: 'var(--border-color)' }}>âž”</span>
            <div style={{
              display: 'flex', alignItems: 'center', gap: '6px',
              color: compareStepIndex >= 4 ? 'var(--success-color)' : (compareStepIndex >= 2 ? 'var(--accent-color)' : 'var(--text-secondary)'),
              fontWeight: (compareStepIndex >= 2 && compareStepIndex < 4) ? 'bold' : 'normal'
            }}>
              {compareStepIndex >= 4 ? <CheckCircle2 size={13} /> : (compareStepIndex >= 2 ? <Activity size={13} className="pulse" /> : <Clock size={13} />)}
              <span>2. Target DB Schema</span>
            </div>
            <span style={{ color: 'var(--border-color)' }}>âž”</span>
            <div style={{
              display: 'flex', alignItems: 'center', gap: '6px',
              color: compareStepIndex >= 4 ? 'var(--accent-color)' : 'var(--text-secondary)',
              fontWeight: compareStepIndex >= 4 ? 'bold' : 'normal'
            }}>
              {compareStepIndex >= 4 ? <Activity size={13} className="pulse" /> : <Clock size={13} />}
              <span>3. Diff Analysis & Risk Evaluation</span>
            </div>
            <span style={{ marginLeft: 'auto', color: 'var(--text-secondary)', fontStyle: 'italic', fontSize: '11px' }}>
              {compareStep}
            </span>
          </div>

          {/* Animated progress bar */}
          <div style={{
            height: '4px',
            width: '100%',
            backgroundColor: 'rgba(255,255,255,0.1)',
            borderRadius: '2px',
            overflow: 'hidden'
          }}>
            <div 
              className="progress-striped"
              style={{
                height: '100%',
                width: compareStepIndex === 0 ? '20%' : compareStepIndex === 1 ? '40%' : compareStepIndex === 2 ? '60%' : compareStepIndex === 3 ? '80%' : '95%',
                backgroundColor: 'var(--accent-color)',
                transition: 'width 0.5s ease'
              }}
            />
          </div>
        </div>
      )}

      {/* Active Script Generation Progress Banner */}
      {isGeneratingScript && (
        <div style={{
          backgroundColor: '#111827',
          borderBottom: '1px solid var(--success-color)',
          padding: '10px 24px',
          display: 'flex',
          flexDirection: 'column',
          gap: '8px',
          boxShadow: '0 4px 16px rgba(0,0,0,0.5)',
          zIndex: 50
        }}>
          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
            <div style={{ display: 'flex', alignItems: 'center', gap: '10px' }}>
              <RefreshCw size={15} className="spin" color="var(--success-color)" />
              <span style={{ fontWeight: '600', fontSize: '13px', color: 'var(--text-primary)' }}>
                Generating Sync Script for {Object.values(checkedIds).filter(Boolean).length} selected object(s)...
              </span>
            </div>
            <span style={{ color: 'var(--success-color)', display: 'flex', alignItems: 'center', gap: '5px', fontWeight: 'bold', fontSize: '12px' }}>
              <Clock size={13} /> {activeSession.scriptElapsed < 10 ? `00:0${activeSession.scriptElapsed}` : `00:${activeSession.scriptElapsed}`} elapsed
            </span>
          </div>
          <div style={{ height: '4px', width: '100%', backgroundColor: 'rgba(255,255,255,0.1)', borderRadius: '2px', overflow: 'hidden' }}>
            <div
              className="progress-striped"
              style={{
                height: '100%',
                width: `${Math.min(95, 25 + activeSession.scriptElapsed * 12)}%`,
                backgroundColor: 'var(--success-color)',
                transition: 'width 0.5s ease'
              }}
            />
          </div>
        </div>
      )}

      {/* Main Workspace */}
      <div style={{ display: 'flex', flex: 1, overflow: 'hidden' }}>
        {/* Left Sidebar: Connection Panel */}
        <aside style={{
          width: '330px',
          borderRight: '1px solid var(--border-color)',
          backgroundColor: 'var(--bg-secondary)',
          display: 'flex',
          flexDirection: 'column',
          flexShrink: 0,
          overflowY: 'auto'
        }}>
          {/* Source Config */}
          <div style={{ padding: '16px 20px', borderBottom: '1px solid var(--border-color)' }}>
            <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', marginBottom: '12px' }}>
              <h3 style={{ display: 'flex', alignItems: 'center', gap: '8px', margin: 0, fontSize: '13px', textTransform: 'uppercase', color: 'var(--text-secondary)', letterSpacing: '1px' }}>
                <span style={{ width: '8px', height: '8px', borderRadius: '50%', backgroundColor: 'var(--accent-color)' }}></span>
                Source Database
              </h3>
              <div style={{ display: 'flex', gap: '6px' }}>
                <button 
                  onClick={() => setShowSaveProfileModal('source')}
                  title="Save connection as profile"
                  style={iconButtonStyle}
                >
                  <Bookmark size={13} />
                </button>
              </div>
            </div>

            {/* Profiles Dropdown for Source */}
            <div style={{ marginBottom: '12px' }}>
              <select 
                value={profiles.find(p => p.id === source.credentialProfileId || sameConnection(p.config, source))?.id || ''}
                onChange={e => {
                  const found = profiles.find(p => p.id === e.target.value);
                  if (found) applyProfile(found, 'source');
                }}
                style={{ ...selectStyle, width: '100%', padding: '6px 10px', fontSize: '12px' }}
              >
                <option value="" disabled>-- {profiles.length > 0 ? `Load Saved Profile (${profiles.length})` : 'No Saved Profiles (click ðŸ”– to save)'} --</option>
                {profiles.map(p => (
                  <option key={p.id} value={p.id}>{p.name} [{p.environment}]</option>
                ))}
              </select>
            </div>


            <div style={{ display: 'flex', flexDirection: 'column', gap: '10px' }}>
              <ProviderFields value={source} onChange={config => { setSource(config); setSourceDatabases([]); }} />
              <div>
                <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'block', marginBottom: '3px' }}>Host / server</label>
                <input type="text" value={source.server} onChange={e => setSource({...source, server: e.target.value})} style={inputStyle} />
              </div>
              <div>
                <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'block', marginBottom: '3px' }}>Database Name</label>
                <div style={{ display: 'flex', gap: '6px' }}>
                  {sourceDatabases.length > 0 ? (
                    <select 
                      value={source.database} 
                      onChange={e => setSource({...source, database: e.target.value})} 
                      style={{ ...selectStyle, flex: 1, padding: '7px 10px' }}
                    >
                      <option value="">-- Select Database --</option>
                      {sourceDatabases.map(db => (
                        <option key={db} value={db}>{db}</option>
                      ))}
                    </select>
                  ) : (
                    <input 
                      type="text" 
                      placeholder="Database Name"
                      value={source.database} 
                      onChange={e => setSource({...source, database: e.target.value})} 
                      style={{ ...inputStyle, flex: 1 }} 
                    />
                  )}
                  <button 
                    onClick={() => fetchDatabases('source')} 
                    disabled={isLoadingSourceDbs}
                    style={refreshDbsButtonStyle}
                    title="Load databases from server"
                  >
                    <RefreshCw size={13} className={isLoadingSourceDbs ? "spin" : ""} />
                  </button>
                </div>
              </div>
              <div>
                <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'block', marginBottom: '3px' }}>Authentication</label>
                <select 
                  value={source.useSqlAuthentication ? "sql" : "windows"} 
                  onChange={e => setSource({...source, authentication: e.target.value === "sql" ? "Password" : "Integrated", useSqlAuthentication: e.target.value === "sql"})} 
                  style={{ ...selectStyle, width: '100%', padding: '7px 10px' }}
                >
                  {(source.provider || 'SqlServer') === 'SqlServer' && <option value="windows">Windows Authentication</option>}
                  <option value="sql">Username and password</option>
                </select>
              </div>
              {source.useSqlAuthentication && (
                <>
                  <div>
                    <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'block', marginBottom: '3px' }}>Username</label>
                    <input type="text" placeholder="Username" value={source.username} onChange={e => setSource({...source, username: e.target.value})} style={inputStyle} />
                  </div>
                  <div>
                    <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'block', marginBottom: '3px' }}>Password</label>
                    <input type="password" placeholder="Password (leave blank to reuse a saved profile)" value={source.password} onChange={e => setSource({...source, password: e.target.value})} style={inputStyle} />
                  </div>
                </>
              )}
              <div style={{ display: 'flex', gap: '12px' }}>
                <div style={{ display: 'flex', alignItems: 'center', gap: '5px' }}>
                  <input type="checkbox" id="srcTrust" checked={source.trustServerCertificate} onChange={e => setSource({...source, trustServerCertificate: e.target.checked})} />
                  <label htmlFor="srcTrust" style={{ fontSize: '11px', cursor: 'pointer' }}>Trust Cert</label>
                </div>
                <div style={{ display: 'flex', alignItems: 'center', gap: '5px' }}>
                  <input type="checkbox" id="srcEncrypt" checked={source.encrypt} onChange={e => setSource({...source, encrypt: e.target.checked})} />
                  <label htmlFor="srcEncrypt" style={{ fontSize: '11px', cursor: 'pointer' }}>Encrypt</label>
                </div>
                <div style={{ display: 'flex', alignItems: 'center', gap: '5px' }}>
                  <input type="checkbox" id="srcMultiSubnet" checked={source.multiSubnetFailover} onChange={e => setSource({...source, multiSubnetFailover: e.target.checked})} />
                  <label htmlFor="srcMultiSubnet" style={{ fontSize: '11px', cursor: 'pointer' }} title="Multi-Subnet Failover">MultiSubnet</label>
                </div>
              </div>
              <ConnectionTimeoutSelector 
                value={source.connectionTimeout || 15} 
                onChange={val => setSource({...source, connectionTimeout: val})} 
              />
              <button 
                onClick={() => testConnection('source')} 
                disabled={isTestingConnection === 'source'}
                style={secondaryButtonStyle}
              >
                {isTestingConnection === 'source' ? (
                  <span style={{ display: 'flex', alignItems: 'center', justifyContent: 'center', gap: '6px' }}>
                    <RefreshCw size={12} className="spin" /> Testing Connection...
                  </span>
                ) : (
                  "Test Connection"
                )}
              </button>
            </div>
          </div>

          {/* Swap Button */}
          <div style={{ 
            display: 'flex', 
            justifyContent: 'center', 
            margin: '-12px 0', 
            zIndex: 10, 
            position: 'relative' 
          }}>
            <button 
              onClick={swapSourceAndTarget}
              title="Swap Source & Target"
              style={{
                display: 'flex',
                alignItems: 'center',
                justifyContent: 'center',
                gap: '6px',
                backgroundColor: 'var(--bg-tertiary)',
                border: '1px solid var(--border-color)',
                color: 'var(--text-primary)',
                padding: '5px 12px',
                borderRadius: '20px',
                cursor: 'pointer',
                fontSize: '11px',
                fontWeight: '600',
                boxShadow: '0 2px 8px rgba(0,0,0,0.2)'
              }}
            >
              <ArrowUpDown size={12} />
              Swap
            </button>
          </div>

          {/* Target Config */}
          <div style={{ padding: '16px 20px', borderBottom: '1px solid var(--border-color)' }}>
            <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', marginBottom: '12px' }}>
              <h3 style={{ display: 'flex', alignItems: 'center', gap: '8px', margin: 0, fontSize: '13px', textTransform: 'uppercase', color: 'var(--text-secondary)', letterSpacing: '1px' }}>
                <span style={{ width: '8px', height: '8px', borderRadius: '50%', backgroundColor: 'var(--warning-color)' }}></span>
                Target Database
              </h3>
              <div style={{ display: 'flex', gap: '6px' }}>
                <button 
                  onClick={() => setShowSaveProfileModal('target')}
                  title="Save connection as profile"
                  style={iconButtonStyle}
                >
                  <Bookmark size={13} />
                </button>
              </div>
            </div>

            {/* Profiles Dropdown for Target */}
            <div style={{ marginBottom: '12px' }}>
              <select 
                value={profiles.find(p => p.id === target.credentialProfileId || sameConnection(p.config, target))?.id || ''}
                onChange={e => {
                  const found = profiles.find(p => p.id === e.target.value);
                  if (found) applyProfile(found, 'target');
                }}
                style={{ ...selectStyle, width: '100%', padding: '6px 10px', fontSize: '12px' }}
              >
                <option value="" disabled>-- {profiles.length > 0 ? `Load Saved Profile (${profiles.length})` : 'No Saved Profiles (click ðŸ”– to save)'} --</option>
                {profiles.map(p => (
                  <option key={p.id} value={p.id}>{p.name} [{p.environment}]</option>
                ))}
              </select>
            </div>


            <div style={{ display: 'flex', flexDirection: 'column', gap: '10px' }}>
              <ProviderFields value={target} onChange={config => { setTarget(config); setTargetDatabases([]); }} />
              <div>
                <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'block', marginBottom: '3px' }}>Host / server</label>
                <input type="text" value={target.server} onChange={e => setTarget({...target, server: e.target.value})} style={inputStyle} />
              </div>
              <div>
                <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'block', marginBottom: '3px' }}>Database Name</label>
                <div style={{ display: 'flex', gap: '6px' }}>
                  {targetDatabases.length > 0 ? (
                    <select 
                      value={target.database} 
                      onChange={e => setTarget({...target, database: e.target.value})} 
                      style={{ ...selectStyle, flex: 1, padding: '7px 10px' }}
                    >
                      <option value="">-- Select Database --</option>
                      {targetDatabases.map(db => (
                        <option key={db} value={db}>{db}</option>
                      ))}
                    </select>
                  ) : (
                    <input 
                      type="text" 
                      placeholder="Database Name"
                      value={target.database} 
                      onChange={e => setTarget({...target, database: e.target.value})} 
                      style={{ ...inputStyle, flex: 1 }} 
                    />
                  )}
                  <button 
                    onClick={() => fetchDatabases('target')} 
                    disabled={isLoadingTargetDbs}
                    style={refreshDbsButtonStyle}
                    title="Load databases from server"
                  >
                    <RefreshCw size={13} className={isLoadingTargetDbs ? "spin" : ""} />
                  </button>
                </div>
              </div>
              <div>
                <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'block', marginBottom: '3px' }}>Authentication</label>
                <select 
                  value={target.useSqlAuthentication ? "sql" : "windows"} 
                  onChange={e => setTarget({...target, authentication: e.target.value === "sql" ? "Password" : "Integrated", useSqlAuthentication: e.target.value === "sql"})} 
                  style={{ ...selectStyle, width: '100%', padding: '7px 10px' }}
                >
                  {(target.provider || 'SqlServer') === 'SqlServer' && <option value="windows">Windows Authentication</option>}
                  <option value="sql">Username and password</option>
                </select>
              </div>
              {target.useSqlAuthentication && (
                <>
                  <div>
                    <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'block', marginBottom: '3px' }}>Username</label>
                    <input type="text" placeholder="Username" value={target.username} onChange={e => setTarget({...target, username: e.target.value})} style={inputStyle} />
                  </div>
                  <div>
                    <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'block', marginBottom: '3px' }}>Password</label>
                    <input type="password" placeholder="Password (leave blank to reuse a saved profile)" value={target.password} onChange={e => setTarget({...target, password: e.target.value})} style={inputStyle} />
                  </div>
                </>
              )}
              <div style={{ display: 'flex', gap: '12px' }}>
                <div style={{ display: 'flex', alignItems: 'center', gap: '5px' }}>
                  <input type="checkbox" id="tgtTrust" checked={target.trustServerCertificate} onChange={e => setTarget({...target, trustServerCertificate: e.target.checked})} />
                  <label htmlFor="tgtTrust" style={{ fontSize: '11px', cursor: 'pointer' }}>Trust Cert</label>
                </div>
                <div style={{ display: 'flex', alignItems: 'center', gap: '5px' }}>
                  <input type="checkbox" id="tgtEncrypt" checked={target.encrypt} onChange={e => setTarget({...target, encrypt: e.target.checked})} />
                  <label htmlFor="tgtEncrypt" style={{ fontSize: '11px', cursor: 'pointer' }}>Encrypt</label>
                </div>
                <div style={{ display: 'flex', alignItems: 'center', gap: '5px' }}>
                  <input type="checkbox" id="tgtMultiSubnet" checked={target.multiSubnetFailover} onChange={e => setTarget({...target, multiSubnetFailover: e.target.checked})} />
                  <label htmlFor="tgtMultiSubnet" style={{ fontSize: '11px', cursor: 'pointer' }} title="Multi-Subnet Failover">MultiSubnet</label>
                </div>
              </div>
              <ConnectionTimeoutSelector 
                value={target.connectionTimeout || 15} 
                onChange={val => setTarget({...target, connectionTimeout: val})} 
              />
              <button 
                onClick={() => testConnection('target')} 
                disabled={isTestingConnection === 'target'}
                style={secondaryButtonStyle}
              >
                {isTestingConnection === 'target' ? (
                  <span style={{ display: 'flex', alignItems: 'center', justifyContent: 'center', gap: '6px' }}>
                    <RefreshCw size={12} className="spin" /> Testing Connection...
                  </span>
                ) : (
                  "Test Connection"
                )}
              </button>
            </div>
          </div>

          {/* Active Test in Progress indicator */}
          {isTestingConnection && (
            <div style={{ padding: '10px 14px', margin: '14px', borderRadius: '6px', backgroundColor: 'rgba(56, 189, 248, 0.1)', border: '1px solid var(--accent-color)' }}>
              <div style={{ fontWeight: 'bold', display: 'flex', alignItems: 'center', gap: '6px', fontSize: '12px', color: 'var(--accent-color)' }}>
                <RefreshCw size={13} className="spin" /> Testing {isTestingConnection === 'source' ? 'Source' : 'Target'} Database...
              </div>
              <div style={{ fontSize: '11px', color: 'var(--text-secondary)', marginTop: '4px' }}>
                Connecting to {isTestingConnection === 'source' ? source.server : target.server} (Timeout: {(isTestingConnection === 'source' ? source : target).connectionTimeout || 15}s)...
              </div>
            </div>
          )}

          {/* Test Status Logs */}
          {testResult && !isTestingConnection && (
            <div style={{ padding: '12px 16px', margin: '14px', borderRadius: '6px', backgroundColor: testResult.success ? 'rgba(46, 160, 67, 0.15)' : 'rgba(248, 81, 73, 0.15)', border: `1px solid ${testResult.success ? 'var(--success-color)' : 'var(--error-color)'}` }}>
              <div style={{ fontWeight: 'bold', display: 'flex', alignItems: 'center', gap: '6px', marginBottom: '2px', fontSize: '12px' }}>
                {testResult.success ? <CheckCircle2 size={14} color="var(--success-color)" /> : <AlertTriangle size={14} color="var(--error-color)" />}
                {testResult.type === 'source' ? 'Source' : 'Target'} DB Test
              </div>
              <div style={{ fontSize: '11px', opacity: 0.9 }}>{testResult.message}</div>
            </div>
          )}

          {/* Manage Profiles Link */}
          <div style={{ padding: '12px 20px', marginTop: 'auto', display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
            <button 
              onClick={() => setShowManageProfilesModal(true)}
              style={{ background: 'none', border: 'none', color: 'var(--accent-color)', fontSize: '11px', cursor: 'pointer', display: 'flex', alignItems: 'center', gap: '4px' }}
            >
              <Bookmark size={12} />
              Manage Profiles ({profiles.length})
            </button>
            {recents.length > 0 && (
              <span style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'flex', alignItems: 'center', gap: '3px' }}>
                <Clock size={11} /> {recents.length} Recents
              </span>
            )}
          </div>
        </aside>

        {/* Center Panel: Diffs and Script Generator */}
        <main style={{ flex: 1, display: 'flex', flexDirection: 'column', overflow: 'hidden' }}>
          {/* Comparison Action & Filter Header */}
          <div style={{
            height: '48px',
            backgroundColor: 'var(--bg-secondary)',
            borderBottom: '1px solid var(--border-color)',
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'space-between',
            padding: '0 20px',
            flexShrink: 0
          }}>
            <div style={{ display: 'flex', alignItems: 'center', gap: '12px' }}>
              {/* Search */}
              <div style={{ position: 'relative' }}>
                <Search size={14} style={{ position: 'absolute', left: '8px', top: '9px', color: 'var(--text-secondary)' }} />
                <input 
                  type="text" 
                  placeholder="Filter objects..." 
                  value={search}
                  onChange={e => setSearch(e.target.value)}
                  style={{
                    backgroundColor: 'var(--bg-primary)',
                    border: '1px solid var(--border-color)',
                    borderRadius: '4px',
                    color: 'var(--text-primary)',
                    padding: '5px 12px 5px 28px',
                    fontSize: '12px',
                    width: '180px'
                  }} 
                />
              </div>

              {/* Type Filter */}
              <select value={typeFilter} onChange={e => setTypeFilter(e.target.value)} style={selectStyle}>
                <option value="All">All Types</option>
                {[...new Set(diffItems.map(i => i.type))].sort().map(type => <option key={type} value={type}>{type}</option>)}
              </select>

              {/* Status Filter */}
              <select value={statusFilter} onChange={e => setStatusFilter(e.target.value)} style={selectStyle}>
                <option value="All">All Statuses</option>
                <option value="Different">Different</option>
                <option value="OnlyInSource">Only in Source</option>
                <option value="OnlyInTarget">Only in Target</option>
                <option value="Identical">Identical</option>
              </select>

              {/* Risk Filter */}
              <label style={{ fontSize: 11, display: 'flex', alignItems: 'center', gap: 4 }} title="Keep this off to block potentially destructive changes. Table recreation is always blocked."><input type="checkbox" checked={activeSession.allowDataLoss} disabled={isExecuting} onChange={e => updateActiveTab({ allowDataLoss: e.target.checked, plan: null, syncScript: '', preflightResult: null })} />Allow possible data loss</label>
              <select value={riskFilter} onChange={e => setRiskFilter(e.target.value)} style={selectStyle}>
                <option value="All">All Risk Levels</option>
                <option value="High">High Risk Only</option>
                <option value="Medium">Medium Risk Only</option>
                <option value="Low">Low Risk Only</option>
                <option value="None">No Risk (Identical)</option>
              </select>
            </div>

            {/* Script Generator Buttons */}
            <div style={{ display: 'flex', gap: '8px' }}>
              <button 
                onClick={generateRollbackScript}
                disabled={diffItems.length === 0 || isGeneratingRollback}
                style={{
                  display: 'flex',
                  alignItems: 'center',
                  gap: '6px',
                  backgroundColor: 'var(--bg-tertiary)',
                  border: '1px solid var(--border-color)',
                  color: 'var(--text-primary)',
                  padding: '6px 12px',
                  borderRadius: '4px',
                  fontWeight: '600',
                  fontSize: '12px',
                  cursor: diffItems.length === 0 ? 'not-allowed' : 'pointer',
                  opacity: diffItems.length === 0 ? 0.5 : 1
                }}
                title="Read recovery steps before a deployment"
              >
                <RotateCcw size={13} />
                Recovery guide
              </button>

              <button 
                onClick={generateSyncScript}
                disabled={diffItems.length === 0 || isGeneratingScript}
                style={{
                  display: 'flex',
                  alignItems: 'center',
                  gap: '6px',
                  backgroundColor: 'var(--success-color)',
                  color: '#fff',
                  border: 'none',
                  padding: '6px 12px',
                  borderRadius: '4px',
                  fontWeight: '600',
                  fontSize: '12px',
                  cursor: diffItems.length === 0 ? 'not-allowed' : 'pointer',
                  opacity: diffItems.length === 0 ? 0.5 : 1
                }}
              >
                <Code size={13} />
                Generate Script ({Object.values(checkedIds).filter(Boolean).length})
              </button>
            </div>
          </div>

          {/* Dynamic tabs for Side-by-side Diffs or script Console */}
          <div style={{ flex: 1, display: 'flex', flexDirection: 'column', overflow: 'hidden' }}>
            {/* Tab Headers */}
            <div style={{ display: 'flex', backgroundColor: 'var(--bg-secondary)', borderBottom: '1px solid var(--border-color)', flexShrink: 0, alignItems: 'center' }}>
              <button 
                onClick={() => setActiveTab('diff')} 
                style={{
                  padding: '10px 18px',
                  border: 'none',
                  backgroundColor: activeTab === 'diff' ? 'var(--bg-primary)' : 'transparent',
                  color: activeTab === 'diff' ? 'var(--accent-color)' : 'var(--text-secondary)',
                  borderBottom: activeTab === 'diff' ? '2px solid var(--accent-color)' : 'none',
                  cursor: 'pointer',
                  fontWeight: '600',
                  fontSize: '13px'
                }}
              >
                Object Comparison
              </button>
              <button 
                onClick={() => setActiveTab('script')}
                disabled={!syncScript}
                style={{
                  padding: '10px 18px',
                  border: 'none',
                  backgroundColor: activeTab === 'script' ? 'var(--bg-primary)' : 'transparent',
                  color: activeTab === 'script' ? 'var(--accent-color)' : 'var(--text-secondary)',
                  borderBottom: activeTab === 'script' ? '2px solid var(--accent-color)' : 'none',
                  cursor: 'pointer',
                  fontWeight: '600',
                  fontSize: '13px',
                  opacity: syncScript ? 1 : 0.5
                }}
              >
                Consolidated Script
              </button>
              <button 
                onClick={() => setActiveTab('rollback')}
                disabled={!rollbackScript}
                style={{
                  padding: '10px 18px',
                  border: 'none',
                  backgroundColor: activeTab === 'rollback' ? 'var(--bg-primary)' : 'transparent',
                  color: activeTab === 'rollback' ? 'var(--accent-color)' : 'var(--text-secondary)',
                  borderBottom: activeTab === 'rollback' ? '2px solid var(--accent-color)' : 'none',
                  cursor: 'pointer',
                  fontWeight: '600',
                  fontSize: '13px',
                  opacity: rollbackScript ? 1 : 0.5
                }}
              >
                Recovery guide
              </button>

              {/* Risk metrics badges in header */}
              {checkedItems.length > 0 && (
                <div style={{ marginLeft: '12px', display: 'flex', alignItems: 'center', gap: '8px', fontSize: '11px' }}>
                  {needsRiskAcknowledgment && (
                    <span style={{ display: 'flex', alignItems: 'center', gap: '3px', backgroundColor: 'rgba(239, 68, 68, 0.2)', color: '#ef4444', padding: '2px 8px', borderRadius: '12px', fontWeight: 'bold' }}>
                      <ShieldAlert size={12} /> {highRiskCount} High Risk
                    </span>
                  )}
                  {mediumRiskCount > 0 && (
                    <span style={{ display: 'flex', alignItems: 'center', gap: '3px', backgroundColor: 'rgba(245, 158, 11, 0.2)', color: '#f59e0b', padding: '2px 8px', borderRadius: '12px', fontWeight: 'bold' }}>
                      <AlertTriangle size={12} /> {mediumRiskCount} Medium
                    </span>
                  )}
                  {lowRiskCount > 0 && (
                    <span style={{ display: 'flex', alignItems: 'center', gap: '3px', backgroundColor: 'rgba(56, 189, 248, 0.2)', color: '#38bdf8', padding: '2px 8px', borderRadius: '12px', fontWeight: 'bold' }}>
                      <ShieldCheck size={12} /> {lowRiskCount} Low
                    </span>
                  )}
                </div>
              )}

              {(sourceVersion || targetVersion) && (
                <div style={{ marginLeft: 'auto', display: 'flex', alignItems: 'center', gap: '15px', paddingRight: '20px', fontSize: '11px' }}>
                  <div style={{ display: 'flex', gap: '6px' }}>
                    <span style={{ color: 'var(--text-secondary)' }}>Source:</span>
                    <span style={{ fontWeight: '600' }} title={sourceVersion}>{sourceVersion ? (sourceVersion.length > 25 ? sourceVersion.substring(0, 25) + '...' : sourceVersion) : 'Unknown'}</span>
                  </div>
                  <div style={{ display: 'flex', gap: '6px' }}>
                    <span style={{ color: 'var(--text-secondary)' }}>Target:</span>
                    <span style={{ fontWeight: '600' }} title={targetVersion}>{targetVersion ? (targetVersion.length > 25 ? targetVersion.substring(0, 25) + '...' : targetVersion) : 'Unknown'}</span>
                  </div>
                </div>
              )}
            </div>

            {/* TAB 1: Diff View */}
            {activeTab === 'diff' ? (
              <div style={{ display: 'flex', flex: 1, overflow: 'hidden' }}>
                {/* List Grid Panel */}
                <div style={{
                  width: '50%',
                  borderRight: '1px solid var(--border-color)',
                  overflowY: 'auto',
                  backgroundColor: 'var(--bg-primary)'
                }}>
                  <table style={{ width: '100%', borderCollapse: 'collapse', textAlign: 'left' }}>
                    <thead>
                      <tr style={{ borderBottom: '1px solid var(--border-color)', backgroundColor: 'var(--bg-secondary)', color: 'var(--text-secondary)', fontSize: '11px' }}>
                        <th style={{ padding: '8px 10px', width: '36px', textAlign: 'center' }}>
                          <input 
                            type="checkbox" 
                            onChange={toggleAll}
                            checked={diffItems.filter(i => i.status !== 'Identical').length > 0 && Object.values(checkedIds).filter(Boolean).length === diffItems.filter(i => i.status !== 'Identical').length} 
                          />
                        </th>
                        <th style={{ padding: '8px 10px' }}>Object Name</th>
                        <th style={{ padding: '8px 10px', width: '110px' }}>Type</th>
                        <th style={{ padding: '8px 10px', width: '90px' }}>Status</th>
                        <th style={{ padding: '8px 10px', width: '90px' }}>Risk</th>
                      </tr>
                    </thead>
                    <tbody>
                      {filteredItems.map(item => (
                        <tr 
                          key={item.id} 
                          onClick={() => setSelectedItem(item)}
                          style={{
                            borderBottom: '1px solid var(--border-color)',
                            backgroundColor: selectedItem?.id === item.id ? 'rgba(56, 189, 248, 0.08)' : 'transparent',
                            cursor: 'pointer',
                            fontSize: '12px',
                            transition: 'background-color 0.15s'
                          }}
                        >
                          <td style={{ padding: '8px 10px', textAlign: 'center' }} onClick={e => e.stopPropagation()}>
                            {item.status !== 'Identical' ? (
                              <input 
                                type="checkbox" 
                                checked={!!checkedIds[item.id]} 
                                onChange={() => toggleCheck(item.id)} 
                              />
                            ) : (
                              <Check size={14} color="var(--success-color)" style={{ margin: '0 auto' }} />
                            )}
                          </td>
                          <td style={{ padding: '8px 10px', fontWeight: '500' }}>{item.name}</td>
                          <td style={{ padding: '8px 10px', color: 'var(--text-secondary)' }}>{item.type}</td>
                          <td style={{ padding: '8px 10px' }}>
                            <span style={{
                              padding: '2px 6px',
                              borderRadius: '4px',
                              fontSize: '10px',
                              fontWeight: '600',
                              backgroundColor: getStatusBg(item.status),
                              color: getStatusColor(item.status)
                            }}>
                              {item.status}
                            </span>
                          </td>
                          <td style={{ padding: '8px 10px' }}>
                            {item.riskLevel && item.riskLevel !== 'None' ? (
                              <span 
                                title={(item.riskReasons || []).join('\n')}
                                style={{
                                  padding: '2px 6px',
                                  borderRadius: '4px',
                                  fontSize: '10px',
                                  fontWeight: 'bold',
                                  backgroundColor: getRiskBg(item.riskLevel),
                                  color: getRiskColor(item.riskLevel),
                                  display: 'inline-flex',
                                  alignItems: 'center',
                                  gap: '3px'
                                }}
                              >
                                {item.riskLevel === 'High' && <ShieldAlert size={10} />}
                                {item.riskLevel}
                              </span>
                            ) : (
                              <span style={{ color: 'var(--text-secondary)', fontSize: '10px' }}>-</span>
                            )}
                          </td>
                        </tr>
                      ))}
                      {filteredItems.length === 0 && (
                        <tr>
                          <td colSpan={5} style={{ padding: '60px 20px', textAlign: 'center' }}>
                            {isComparing ? (
                              <div style={{ display: 'flex', flexDirection: 'column', alignItems: 'center', gap: '14px' }}>
                                <RefreshCw size={32} className="spin" color="var(--accent-color)" />
                                <div style={{ fontSize: '15px', fontWeight: 'bold', color: 'var(--text-primary)' }}>
                                  Analyzing & Comparing Database Schemas...
                                </div>
                                <div style={{ fontSize: '12px', color: 'var(--text-secondary)', maxWidth: '380px', lineHeight: 1.6 }}>
                                  {compareStep || 'Querying SQL Server sys catalog tables, views, stored procedures, and foreign keys...'}
                                </div>
                                <div style={{ display: 'inline-flex', alignItems: 'center', gap: '6px', padding: '4px 12px', borderRadius: '16px', backgroundColor: 'var(--bg-tertiary)', fontSize: '11px', color: 'var(--accent-color)', fontWeight: '600' }}>
                                  <Clock size={12} /> {compareElapsed < 10 ? `00:0${compareElapsed}` : `00:${compareElapsed}`} elapsed â€¢ Timeouts: {source.connectionTimeout || 15}s / {target.connectionTimeout || 15}s
                                </div>
                              </div>
                            ) : (
                              <div style={{ color: 'var(--text-secondary)', textTransform: 'uppercase', letterSpacing: '1px' }}>
                                No comparison results. Use 'Compare Schemas' to load.
                              </div>
                            )}
                          </td>
                        </tr>
                      )}
                    </tbody>
                  </table>
                </div>

                {/* Monaco Diff Viewer Panel */}
                <div style={{ flex: 1, display: 'flex', flexDirection: 'column', backgroundColor: '#1e1e1e' }}>
                  {selectedItem ? (
                    <div style={{ display: 'flex', flexDirection: 'column', height: '100%' }}>
                      <div style={{
                        height: '36px',
                        backgroundColor: 'var(--bg-secondary)',
                        borderBottom: '1px solid var(--border-color)',
                        display: 'flex',
                        alignItems: 'center',
                        justifyContent: 'space-between',
                        padding: '0 16px',
                        fontSize: '12px'
                      }}>
                        <span style={{ color: 'var(--accent-color)', fontWeight: 'bold' }}>Source DDL (Target Preview)</span>
                        <span style={{ color: 'var(--text-secondary)' }}>Side-by-side SQL definitions</span>
                        <span style={{ color: 'var(--warning-color)', fontWeight: 'bold' }}>Target DDL</span>
                      </div>
                      
                      {/* Risk notice box if risk exists on selected item */}
                      {selectedItem.riskReasons && selectedItem.riskReasons.length > 0 && (
                        <div style={{
                          backgroundColor: selectedItem.riskLevel === 'High' ? 'rgba(239, 68, 68, 0.15)' : 'rgba(245, 158, 11, 0.1)',
                          borderBottom: `1px solid ${selectedItem.riskLevel === 'High' ? '#ef4444' : '#f59e0b'}`,
                          padding: '6px 16px',
                          fontSize: '11px',
                          display: 'flex',
                          alignItems: 'center',
                          gap: '8px'
                        }}>
                          <ShieldAlert size={14} color={selectedItem.riskLevel === 'High' ? '#ef4444' : '#f59e0b'} />
                          <span><strong>Risk Notes:</strong> {selectedItem.riskReasons.join(' | ')}</span>
                        </div>
                      )}

                      <div style={{ flex: 1 }}>
                        <DiffEditor
                          theme="vs-dark"
                          language="sql"
                          original={selectedItem.sourceDdl || '/* Empty DDL */'}
                          modified={selectedItem.targetDdl || '/* Empty DDL */'}
                          options={{
                            readOnly: true,
                            minimap: { enabled: false },
                            scrollBeyondLastLine: false,
                            fontSize: 13
                          }}
                        />
                      </div>
                    </div>
                  ) : (
                    <div style={{ flex: 1, display: 'flex', flexDirection: 'column', alignItems: 'center', justifyContent: 'center', color: 'var(--text-secondary)', gap: '12px', padding: '20px' }}>
                      {isComparing ? (
                        <>
                          <div style={{ position: 'relative', width: '56px', height: '56px', display: 'flex', alignItems: 'center', justifyContent: 'center' }}>
                            <Database size={40} color="var(--accent-color)" />
                            <RefreshCw size={20} className="spin" color="var(--accent-color)" style={{ position: 'absolute' }} />
                          </div>
                          <div style={{ textAlign: 'center' }}>
                            <div style={{ fontWeight: '600', color: 'var(--text-primary)', fontSize: '14px', marginBottom: '4px' }}>
                              Comparing Database Objects
                            </div>
                            <div style={{ fontSize: '12px', color: 'var(--text-secondary)', maxWidth: '360px' }}>
                              {compareStep}
                            </div>
                          </div>
                        </>
                      ) : (
                        <>
                          <Code size={40} />
                          <span>Select an object to inspect structural differences</span>
                        </>
                      )}
                    </div>
                  )}
                </div>
              </div>
            ) : activeTab === 'script' ? (
              /* TAB 2: Consolidated Script Code Editor */
              <div style={{ flex: 1, display: 'flex', flexDirection: 'column', backgroundColor: '#1e1e1e' }}>
                <div style={{
                  height: '44px',
                  backgroundColor: 'var(--bg-secondary)',
                  borderBottom: '1px solid var(--border-color)',
                  display: 'flex',
                  alignItems: 'center',
                  justifyContent: 'space-between',
                  padding: '0 20px',
                  flexShrink: 0
                }}>
                  <span style={{ fontSize: '13px', display: 'flex', alignItems: 'center', gap: '6px' }}>
                    <FileText size={14} color="var(--success-color)" />
                    Target Synchronization Script ({checkedItems.length} objects)
                  </span>
                  
                  <div style={{ display: 'flex', gap: '8px', alignItems: 'center' }}>
                    <button 
                      onClick={() => copyToClipboard(syncScript, false)}
                      style={smallActionButtonStyle}
                    >
                      {isCopied ? <Check size={13} color="var(--success-color)" /> : <Copy size={13} />}
                      {isCopied ? 'Copied!' : 'Copy Script'}
                    </button>
                    <button 
                      onClick={() => saveScriptToFile(syncScript, 'sync_migration')}
                      style={smallActionButtonStyle}
                    >
                      <Download size={13} />
                      Save .SQL
                    </button>
                    <button 
                      onClick={() => {
                        setShowExecuteModal(true);
                        setExecutionResult(null);
                        setTypedDbConfirm('');
                        setAcknowledgedRisk(false);
                      }}
                      style={{
                        display: 'flex',
                        alignItems: 'center',
                        gap: '6px',
                        backgroundColor: highRiskCount > 0 ? '#dc2626' : 'var(--success-color)',
                        border: 'none',
                        color: '#fff',
                        padding: '6px 12px',
                        borderRadius: '4px',
                        fontSize: '12px',
                        cursor: 'pointer',
                        fontWeight: 'bold'
                      }}
                    >
                      <Terminal size={13} />
                      Execute on Target
                    </button>
                  </div>
                </div>
                <div style={{ flex: 1 }}>
                  <MonacoEditor
                    theme="vs-dark"
                    language="sql"
                    value={syncScript}
                    options={{
                      readOnly: true,
                      minimap: { enabled: true },
                      fontSize: 13
                    }}
                  />
                </div>
              </div>
            ) : (
              /* TAB 3: Recovery guide Code Editor */
              <div style={{ flex: 1, display: 'flex', flexDirection: 'column', backgroundColor: '#1e1e1e' }}>
                <div style={{
                  height: '44px',
                  backgroundColor: 'var(--bg-secondary)',
                  borderBottom: '1px solid var(--border-color)',
                  display: 'flex',
                  alignItems: 'center',
                  justifyContent: 'space-between',
                  padding: '0 20px',
                  flexShrink: 0
                }}>
                  <span style={{ fontSize: '13px', display: 'flex', alignItems: 'center', gap: '6px' }}>
                    <RotateCcw size={14} color="var(--warning-color)" />
                    Recovery guide: backup restoration or a newly approved reverse comparison
                  </span>
                  
                  <div style={{ display: 'flex', gap: '8px', alignItems: 'center' }}>
                    <button 
                      onClick={() => copyToClipboard(rollbackScript, true)}
                      style={smallActionButtonStyle}
                    >
                      {isRollbackCopied ? <Check size={13} color="var(--success-color)" /> : <Copy size={13} />}
                      {isRollbackCopied ? 'Copied!' : 'Copy guide'}
                    </button>
                    <button 
                      onClick={() => downloadFile('SQLDiff-recovery-guide.txt', rollbackScript, 'text/plain')}
                      style={smallActionButtonStyle}
                    >
                      <Download size={13} />
                      Save guide
                    </button>

                  </div>
                </div>
                <div style={{ flex: 1 }}>
                  <MonacoEditor
                    theme="vs-dark"
                    language="sql"
                    value={rollbackScript}
                    options={{
                      readOnly: true,
                      minimap: { enabled: true },
                      fontSize: 13
                    }}
                  />
                </div>
              </div>
            )}
          </div>
        </main>
      </div>

      {/* MODAL 1: Save Profile Dialog */}
      {showSaveProfileModal && (
        <div style={modalBackdropStyle}>
          <div style={modalContainerStyle}>
            <div style={modalHeaderStyle}>
              <h3 style={{ margin: 0, fontSize: '16px' }}>Save Connection Profile</h3>
              <button onClick={() => setShowSaveProfileModal(null)} style={closeButtonStyle}><X size={16} /></button>
            </div>
            <div style={{ padding: '20px', display: 'flex', flexDirection: 'column', gap: '14px' }}>
              <div>
                <label style={{ fontSize: '12px', color: 'var(--text-secondary)', display: 'block', marginBottom: '4px' }}>Profile Name</label>
                <input 
                  type="text" 
                  placeholder="e.g. Local Dev SQL, AWS Staging" 
                  value={newProfileName} 
                  onChange={e => setNewProfileName(e.target.value)} 
                  style={inputStyle}
                  autoFocus 
                />
              </div>
              <div>
                <label style={{ fontSize: '12px', color: 'var(--text-secondary)', display: 'block', marginBottom: '4px' }}>Environment</label>
                <select 
                  value={newProfileEnv} 
                  onChange={e => setNewProfileEnv(e.target.value as EnvironmentType)} 
                  style={{ ...selectStyle, width: '100%', padding: '8px' }}
                >
                  <option value="Development">Development (Dev)</option>
                  <option value="Testing">Testing / QA</option>
                  <option value="Staging">Staging</option>
                  <option value="Production">Production</option>
                </select>
              </div>
              <label style={{ fontSize: 12 }}><input type="checkbox" checked={rememberPassword} onChange={e => setRememberPassword(e.target.checked)} /> Remember password in protected storage</label>
              <div style={{ fontSize: '12px', color: 'var(--text-secondary)', background: 'var(--bg-primary)', padding: '10px', borderRadius: '4px' }}>
                <div>Server: <strong>{(showSaveProfileModal === 'source' ? source : target).server}</strong></div>
                <div>Database: <strong>{(showSaveProfileModal === 'source' ? source : target).database || '(default)'}</strong></div>
                <div>Timeout: <strong>{(showSaveProfileModal === 'source' ? source : target).connectionTimeout || 15}s</strong></div>
              </div>
            </div>
            <div style={modalFooterStyle}>
              <button onClick={() => setShowSaveProfileModal(null)} style={secondaryButtonStyle}>Cancel</button>
              <button onClick={() => saveProfile(showSaveProfileModal)} style={primaryButtonStyle}>Save Profile</button>
            </div>
          </div>
        </div>
      )}

      {/* MODAL 2: Manage Profiles Dialog */}
      {showManageProfilesModal && (
        <div style={modalBackdropStyle}>
          <div style={{ ...modalContainerStyle, width: '560px' }}>
            <div style={modalHeaderStyle}>
              <h3 style={{ margin: 0, fontSize: '16px' }}>Saved Connection Profiles</h3>
              <button onClick={() => setShowManageProfilesModal(false)} style={closeButtonStyle}><X size={16} /></button>
            </div>
            <div style={{ padding: '20px', maxHeight: '420px', overflowY: 'auto' }}>
              {profiles.length === 0 ? (
                <div style={{ textAlign: 'center', color: 'var(--text-secondary)', padding: '20px' }}>No profiles saved yet.</div>
              ) : (
                <div style={{ display: 'flex', flexDirection: 'column', gap: '8px' }}>
                  {profiles.map(p => (
                    <div key={p.id} style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', padding: '10px 14px', backgroundColor: 'var(--bg-primary)', borderRadius: '6px', border: '1px solid var(--border-color)' }}>
                      <div>
                        <div style={{ fontWeight: 'bold', fontSize: '13px', display: 'flex', alignItems: 'center', gap: '8px' }}>
                          {p.name}
                          <span style={{ fontSize: '10px', padding: '2px 6px', borderRadius: '4px', backgroundColor: getEnvBadgeBg(p.environment), color: getEnvBadgeColor(p.environment) }}>
                            {p.environment}
                          </span>
                        </div>
                        <div style={{ fontSize: '11px', color: 'var(--text-secondary)', marginTop: '2px' }}>
                          {p.config.server} / {p.config.database || '(default)'} â€¢ {p.config.connectionTimeout || 15}s timeout
                        </div>
                      </div>
                      <div style={{ display: 'flex', gap: '6px' }}>
                        <button onClick={() => { applyProfile(p, 'source'); setShowManageProfilesModal(false); }} style={microButtonStyle}>Set Source</button>
                        <button onClick={() => { applyProfile(p, 'target'); setShowManageProfilesModal(false); }} style={microButtonStyle}>Set Target</button>
                        <button 
                          onClick={() => {
                            startEditingProfile(p);
                            setShowManageProfilesModal(false);
                          }} 
                          style={{ ...microButtonStyle, color: 'var(--accent-color)' }}
                          title="Edit profile"
                        >
                          <Edit2 size={12} /> Edit
                        </button>
                        <button onClick={() => deleteProfile(p.id)} style={{ ...microButtonStyle, color: 'var(--error-color)' }} title="Delete profile"><Trash2 size={12} /></button>
                      </div>
                    </div>
                  ))}
                </div>
              )}
            </div>
            <div style={modalFooterStyle}>
              <button onClick={() => setShowManageProfilesModal(false)} style={secondaryButtonStyle}>Close</button>
            </div>
          </div>
        </div>
      )}

      {/* MODAL 3: Edit Profile Dialog */}
      {editingProfile && (
        <div style={modalBackdropStyle}>
          <div style={{ ...modalContainerStyle, width: '540px' }}>
            <div style={modalHeaderStyle}>
              <h3 style={{ margin: 0, fontSize: '16px', display: 'flex', alignItems: 'center', gap: '8px' }}>
                <Edit2 size={16} color="var(--accent-color)" />
                Edit Connection Profile
              </h3>
              <button onClick={() => setEditingProfile(null)} style={closeButtonStyle}><X size={16} /></button>
            </div>
            <div style={{ padding: '20px', maxHeight: '520px', overflowY: 'auto', display: 'flex', flexDirection: 'column', gap: '14px' }}>
              <div style={{ display: 'grid', gridTemplateColumns: '1fr 140px', gap: '12px' }}>
                <div>
                  <label style={{ fontSize: '12px', color: 'var(--text-secondary)', display: 'block', marginBottom: '4px' }}>Profile Name</label>
                  <input 
                    type="text" 
                    value={editProfileForm.name} 
                    onChange={e => setEditProfileForm({ ...editProfileForm, name: e.target.value })} 
                    style={inputStyle}
                  />
                </div>
                <div>
                  <label style={{ fontSize: '12px', color: 'var(--text-secondary)', display: 'block', marginBottom: '4px' }}>Environment</label>
                  <select 
                    value={editProfileForm.environment} 
                    onChange={e => setEditProfileForm({ ...editProfileForm, environment: e.target.value as EnvironmentType })} 
                    style={{ ...selectStyle, width: '100%', padding: '7px 8px' }}
                  >
                    <option value="Development">Dev</option>
                    <option value="Testing">Test / QA</option>
                    <option value="Staging">Staging</option>
                    <option value="Production">Production</option>
                  </select>
                </div>
              </div>

              <ProviderFields value={editProfileForm.config} onChange={config => setEditProfileForm({ ...editProfileForm, config })} />
              <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: '12px' }}>
                <div>
                  <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'block', marginBottom: '3px' }}>Host / server</label>
                  <input 
                    type="text" 
                    value={editProfileForm.config.server} 
                    onChange={e => setEditProfileForm({ ...editProfileForm, config: { ...editProfileForm.config, server: e.target.value } })} 
                    style={inputStyle} 
                  />
                </div>
                <div>
                  <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'block', marginBottom: '3px' }}>Database Name</label>
                  <input 
                    type="text" 
                    placeholder="e.g. Master or CustomDb"
                    value={editProfileForm.config.database} 
                    onChange={e => setEditProfileForm({ ...editProfileForm, config: { ...editProfileForm.config, database: e.target.value } })} 
                    style={inputStyle} 
                  />
                </div>
              </div>

              <div>
                <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'block', marginBottom: '3px' }}>Authentication</label>
                <select 
                  value={editProfileForm.config.useSqlAuthentication ? "sql" : "windows"} 
                  onChange={e => setEditProfileForm({
                    ...editProfileForm, 
                    config: { ...editProfileForm.config, authentication: e.target.value === "sql" ? "Password" : "Integrated", useSqlAuthentication: e.target.value === "sql" } 
                  })} 
                  style={{ ...selectStyle, width: '100%', padding: '7px 10px' }}
                >
                  {(editProfileForm.config.provider || 'SqlServer') === 'SqlServer' && <option value="windows">Windows Authentication</option>}
                  <option value="sql">Username and password</option>
                </select>
              </div>

              {editProfileForm.config.useSqlAuthentication && (
                <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: '12px' }}>
                  <div>
                    <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'block', marginBottom: '3px' }}>Username</label>
                    <input 
                      type="text" 
                      value={editProfileForm.config.username} 
                      onChange={e => setEditProfileForm({ ...editProfileForm, config: { ...editProfileForm.config, username: e.target.value } })} 
                      style={inputStyle} 
                    />
                  </div>
                  <div>
                    <label style={{ fontSize: '11px', color: 'var(--text-secondary)', display: 'block', marginBottom: '3px' }}>Password</label>
                    <div style={{ position: 'relative' }}>
                      <input 
                        type={showEditPassword ? "text" : "password"} 
                        value={editProfileForm.config.password} 
                        onChange={e => setEditProfileForm({ ...editProfileForm, config: { ...editProfileForm.config, password: e.target.value } })} 
                        style={{ ...inputStyle, paddingRight: '30px' }} 
                      />
                      <button 
                        type="button" 
                        onClick={() => setShowEditPassword(!showEditPassword)}
                        style={{ position: 'absolute', right: '6px', top: '7px', background: 'none', border: 'none', color: 'var(--text-secondary)', cursor: 'pointer' }}
                        title={showEditPassword ? "Hide password" : "Show password"}
                      >
                        {showEditPassword ? <EyeOff size={14} /> : <Eye size={14} />}
                      </button>
                    </div>
                  </div>
                </div>
              )}

              <div style={{ display: 'flex', gap: '16px', padding: '4px 0' }}>
                <div style={{ display: 'flex', alignItems: 'center', gap: '5px' }}>
                  <input 
                    type="checkbox" 
                    id="editTrust" 
                    checked={editProfileForm.config.trustServerCertificate} 
                    onChange={e => setEditProfileForm({ ...editProfileForm, config: { ...editProfileForm.config, trustServerCertificate: e.target.checked } })} 
                  />
                  <label htmlFor="editTrust" style={{ fontSize: '11px', cursor: 'pointer' }}>Trust Cert</label>
                </div>
                <div style={{ display: 'flex', alignItems: 'center', gap: '5px' }}>
                  <input 
                    type="checkbox" 
                    id="editEncrypt" 
                    checked={editProfileForm.config.encrypt} 
                    onChange={e => setEditProfileForm({ ...editProfileForm, config: { ...editProfileForm.config, encrypt: e.target.checked } })} 
                  />
                  <label htmlFor="editEncrypt" style={{ fontSize: '11px', cursor: 'pointer' }}>Encrypt</label>
                </div>
                <div style={{ display: 'flex', alignItems: 'center', gap: '5px' }}>
                  <input 
                    type="checkbox" 
                    id="editMultiSubnet" 
                    checked={editProfileForm.config.multiSubnetFailover} 
                    onChange={e => setEditProfileForm({ ...editProfileForm, config: { ...editProfileForm.config, multiSubnetFailover: e.target.checked } })} 
                  />
                  <label htmlFor="editMultiSubnet" style={{ fontSize: '11px', cursor: 'pointer' }} title="Multi-Subnet Failover">MultiSubnet</label>
                </div>
              </div>

              <ConnectionTimeoutSelector 
                value={editProfileForm.config.connectionTimeout || 15} 
                onChange={val => setEditProfileForm({ ...editProfileForm, config: { ...editProfileForm.config, connectionTimeout: val } })} 
              />

              {/* In-Modal Connection Test */}
              <div style={{ borderTop: '1px solid var(--border-color)', paddingTop: '12px' }}>
                <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: '10px' }}>
                  <button 
                    type="button" 
                    onClick={testEditConnection} 
                    disabled={isTestingEdit}
                    style={{ ...secondaryButtonStyle, padding: '6px 12px', fontSize: '12px' }}
                  >
                    {isTestingEdit ? (
                      <span style={{ display: 'flex', alignItems: 'center', gap: '6px' }}>
                        <RefreshCw size={12} className="spin" /> Testing Connection...
                      </span>
                    ) : (
                      "Test Connection"
                    )}
                  </button>
                  {editTestResult && (
                    <span style={{ 
                      fontSize: '11px', 
                      display: 'flex', 
                      alignItems: 'center', 
                      gap: '4px',
                      color: editTestResult.success ? 'var(--success-color)' : 'var(--error-color)',
                      fontWeight: '500',
                      maxWidth: '300px',
                      overflow: 'hidden',
                      textOverflow: 'ellipsis',
                      whiteSpace: 'nowrap'
                    }} title={editTestResult.message}>
                      {editTestResult.success ? <CheckCircle2 size={13} /> : <AlertTriangle size={13} />}
                      {editTestResult.message}
                    </span>
                  )}
                </div>
              </div>
            </div>
            <div style={modalFooterStyle}>
              <label style={{ fontSize: 12, marginRight: 'auto' }}><input type="checkbox" checked={editRememberPassword} onChange={e => setEditRememberPassword(e.target.checked)} /> Remember password in protected storage</label>
              <button onClick={() => setEditingProfile(null)} style={secondaryButtonStyle}>Cancel</button>
              <button 
                onClick={saveEditedProfile} 
                disabled={isSavingEdit}
                style={primaryButtonStyle}
              >
                {isSavingEdit ? 'Saving...' : 'Save Changes'}
              </button>
            </div>
          </div>
        </div>
      )}

      {/* MODAL 3: Direct Target Execution Safety Modal */}
      {showExecuteModal && (
        <div style={modalBackdropStyle}>
          <div style={{ ...modalContainerStyle, width: 'min(600px, calc(100vw - 32px))', maxHeight: '90vh', overflowY: 'auto' }}>
            <div style={{
              ...modalHeaderStyle,
              backgroundColor: highRiskCount > 0 ? 'rgba(239, 68, 68, 0.15)' : 'var(--bg-secondary)',
              borderBottomColor: highRiskCount > 0 ? '#ef4444' : 'var(--border-color)'
            }}>
              <h3 style={{ margin: 0, fontSize: '16px', display: 'flex', alignItems: 'center', gap: '8px', color: highRiskCount > 0 ? '#ef4444' : 'inherit' }}>
                <Terminal size={18} />
                Review and approve deployment
              </h3>
              <button onClick={() => setShowExecuteModal(false)} disabled={isExecuting} style={closeButtonStyle}><X size={16} /></button>
            </div>

            <div style={{ padding: '20px', display: 'flex', flexDirection: 'column', gap: '16px' }}>
              <div style={{ background: 'var(--bg-primary)', padding: '12px 16px', borderRadius: '6px', border: '1px solid var(--border-color)', fontSize: '12px' }}>
                <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: '8px' }}>
                  <div><strong>Target Server:</strong> {target.server}</div>
                  <div><strong>Target Database:</strong> <span style={{ color: 'var(--accent-color)', fontWeight: 'bold' }}>{target.database}</span></div>
                  <div><strong>Action Type:</strong> {activeTab === 'rollback' ? 'Rollback / Undo' : 'Forward Migration'}</div>
                  <div><strong>Objects Affected:</strong> {checkedItems.length}</div>
                  {activeTab !== 'rollback' && rollbackScript && (
                    <div style={{ gridColumn: 'span 2', color: 'var(--success-color)', display: 'flex', alignItems: 'center', gap: '4px' }}>
                      <CheckCircle2 size={13} /> Recovery requires a backup or a newly approved reverse comparison. Deleted data cannot be restored by schema scripts.
                    </div>
                  )}
                </div>
              </div>

              {activeTab !== 'rollback' && <section aria-label="Migration preflight" style={{ padding: 12, border: '1px solid var(--border-color)', borderRadius: 6 }}>
                <button style={secondaryButtonStyle} disabled={isExecuting || activeSession.isCheckingPreflight} onClick={runPreflight}>{activeSession.isCheckingPreflight ? 'Checking current data...' : 'Run preflight checks'}</button>
                <p style={{ fontSize: 12, color: 'var(--text-secondary)' }}>The server rechecks this exact plan before execution and verifies the resulting schema afterward. Edited scripts cannot be executed.</p>
                {activeSession.preflightResult && <div role="status" style={{ maxHeight: 180, overflowY: 'auto', fontSize: 12 }}>
                  <strong>{activeSession.preflightResult.canExecute ? 'No blocking data conditions found.' : 'Execution blocked. Resolve the conditions below.'}</strong>
                  {activeSession.preflightResult.issues.map((issue, index) => <p key={index} style={{ color: issue.severity === 'Blocker' ? 'var(--error-color)' : issue.severity === 'Warning' ? 'var(--warning-color)' : 'var(--text-secondary)' }}>
                    <strong>{issue.severity}: {issue.objectName}</strong> â€” {issue.message}{issue.affectedRows != null && ` (${issue.affectedRows.toLocaleString()} affected)`}
                  </p>)}
                </div>}
              </section>}
              {/* Safety Warning for High Risk Changes */}
              {needsRiskAcknowledgment && (
                <div style={{
                  backgroundColor: 'rgba(239, 68, 68, 0.15)',
                  border: '1px solid #ef4444',
                  borderRadius: '6px',
                  padding: '14px',
                  display: 'flex',
                  flexDirection: 'column',
                  gap: '8px'
                }}>
                  <div style={{ display: 'flex', alignItems: 'center', gap: '6px', color: '#ef4444', fontWeight: 'bold', fontSize: '13px' }}>
                    <ShieldAlert size={16} />
                    Review required: existing database objects may change
                  </div>
                  <div style={{ fontSize: '12px', color: '#fca5a5' }}>
                    Review all changes and dependencies. Possible data loss remains blocked unless explicitly enabled during planning.
                  </div>
                  
                  <div style={{ display: 'flex', alignItems: 'center', gap: '8px', marginTop: '6px' }}>
                    <input 
                      type="checkbox" 
                      id="ackRisk" 
                      checked={acknowledgedRisk} 
                      onChange={e => setAcknowledgedRisk(e.target.checked)} 
                    />
                    <label htmlFor="ackRisk" style={{ fontSize: '12px', cursor: 'pointer', fontWeight: '500' }}>
                      I understand this operation will permanently alter or drop existing database objects and data.
                    </label>
                  </div>


                </div>
              )}

              <div><label style={{ fontSize: 12 }}>Type target database name (<strong>{target.database}</strong>) to approve this plan:</label><input aria-label="Confirm target database" value={typedDbConfirm} onChange={e => setTypedDbConfirm(e.target.value)} style={{ ...inputStyle, marginTop: 6 }} /></div>
              {activeSession.plan && <div style={{ fontSize: 11, color: 'var(--text-secondary)' }}>Plan {activeSession.plan.id.slice(0, 12)} Â· expires {new Date(activeSession.plan.expiresAt).toLocaleTimeString()}{activeSession.plan.warnings.map((warning, index) => <p key={index}>{warning}</p>)}</div>}
              {/* Execution Console Output Logs */}
              {executionResult && (
                <div style={{
                  backgroundColor: '#0a0a0c',
                  border: `1px solid ${executionResult.success ? 'var(--success-color)' : 'var(--error-color)'}`,
                  borderRadius: '6px',
                  padding: '12px',
                  maxHeight: '180px',
                  overflowY: 'auto',
                  fontFamily: 'monospace',
                  fontSize: '11px'
                }}>
                  <div style={{ color: executionResult.success ? 'var(--success-color)' : 'var(--error-color)', fontWeight: 'bold', marginBottom: '8px' }}>
                    {executionResult.message}
                  </div>
                  {executionResult.logs.map((log, idx) => (
                    <div key={idx} style={{ color: log.includes('[ERROR]') || log.includes('[FAILED]') ? '#f85149' : log.includes('[COMPLETE]') ? '#2ea043' : '#8d96a0' }}>
                      {log}
                    </div>
                  ))}
                </div>
              )}
            </div>

            <div style={modalFooterStyle}>
              <button onClick={() => setShowExecuteModal(false)} disabled={isExecuting} style={secondaryButtonStyle}>
                {executionResult ? 'Close' : 'Cancel'}
              </button>
              
              <button 
                onClick={executeMigration}
                disabled={executionDisabled}
                style={{
                  display: 'flex',
                  alignItems: 'center',
                  gap: '6px',
                  backgroundColor: highRiskCount > 0 ? '#dc2626' : 'var(--success-color)',
                  color: '#fff',
                  border: 'none',
                  padding: '8px 16px',
                  borderRadius: '4px',
                  fontWeight: 'bold',
                  fontSize: '13px',
                  whiteSpace: 'nowrap', flexShrink: 0,
                  cursor: executionDisabled ? 'not-allowed' : 'pointer',
                  opacity: executionDisabled ? 0.5 : 1
                }}
              >
                {isExecuting ? <RefreshCw size={14} className="spin" /> : <Terminal size={14} />}
                {isExecuting ? 'Deploying and verifying...' : 'Execute Now'}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}

// Styling Constants
const secondaryButtonStyle: React.CSSProperties = {
  width: '100%',
  backgroundColor: 'var(--bg-tertiary)',
  border: '1px solid var(--border-color)',
  color: 'var(--text-primary)',
  borderRadius: '4px',
  padding: '7px',
  fontSize: '12px',
  cursor: 'pointer',
  fontWeight: '600'
};

const primaryButtonStyle: React.CSSProperties = {
  backgroundColor: 'var(--accent-color)',
  color: '#000',
  border: 'none',
  padding: '7px 16px',
  borderRadius: '4px',
  fontSize: '12px',
  fontWeight: 'bold',
  cursor: 'pointer'
};

const smallActionButtonStyle: React.CSSProperties = {
  display: 'flex',
  alignItems: 'center',
  gap: '6px',
  backgroundColor: 'var(--bg-tertiary)',
  border: '1px solid var(--border-color)',
  color: 'var(--text-primary)',
  padding: '5px 10px',
  borderRadius: '4px',
  fontSize: '12px',
  cursor: 'pointer'
};

const iconButtonStyle: React.CSSProperties = {
  background: 'none',
  border: '1px solid var(--border-color)',
  color: 'var(--text-secondary)',
  padding: '4px 6px',
  borderRadius: '4px',
  cursor: 'pointer',
  display: 'flex',
  alignItems: 'center',
  justifyContent: 'center'
};

const refreshDbsButtonStyle: React.CSSProperties = {
  padding: '6px 9px',
  backgroundColor: 'var(--bg-tertiary)',
  border: '1px solid var(--border-color)',
  color: 'var(--text-primary)',
  borderRadius: '4px',
  cursor: 'pointer',
  fontSize: '12px',
  display: 'flex',
  alignItems: 'center',
  justifyContent: 'center',
  flexShrink: 0
};

const dropdownItemStyle: React.CSSProperties = {
  width: '100%',
  textAlign: 'left',
  padding: '8px 12px',
  background: 'none',
  border: 'none',
  color: 'var(--text-primary)',
  fontSize: '12px',
  cursor: 'pointer',
  display: 'block'
};

const microButtonStyle: React.CSSProperties = {
  backgroundColor: 'var(--bg-tertiary)',
  border: '1px solid var(--border-color)',
  color: 'var(--text-primary)',
  padding: '3px 8px',
  borderRadius: '4px',
  fontSize: '11px',
  cursor: 'pointer'
};

const modalBackdropStyle: React.CSSProperties = {
  position: 'fixed',
  top: 0,
  left: 0,
  right: 0,
  bottom: 0,
  backgroundColor: 'rgba(0, 0, 0, 0.75)',
  display: 'flex',
  alignItems: 'center',
  justifyContent: 'center',
  zIndex: 1000
};

const modalContainerStyle: React.CSSProperties = {
  width: '440px',
  backgroundColor: 'var(--bg-secondary)',
  border: '1px solid var(--border-color)',
  borderRadius: '8px',
  boxShadow: '0 8px 30px rgba(0, 0, 0, 0.5)',
  overflow: 'hidden',
  display: 'flex',
  flexDirection: 'column'
};

const modalHeaderStyle: React.CSSProperties = {
  display: 'flex',
  alignItems: 'center',
  justifyContent: 'space-between',
  padding: '14px 20px',
  borderBottom: '1px solid var(--border-color)'
};

const modalFooterStyle: React.CSSProperties = {
  display: 'flex',
  alignItems: 'center',
  justifyContent: 'flex-end',
  gap: '10px',
  padding: '12px 20px',
  borderTop: '1px solid var(--border-color)',
  backgroundColor: 'var(--bg-tertiary)'
};

const closeButtonStyle: React.CSSProperties = {
  background: 'none',
  border: 'none',
  color: 'var(--text-secondary)',
  cursor: 'pointer'
};

const getStatusBg = (status: DiffItem['status']) => {
  switch(status) {
    case 'Identical': return 'rgba(46, 160, 67, 0.15)';
    case 'OnlyInSource': return 'rgba(56, 189, 248, 0.15)';
    case 'OnlyInTarget': return 'rgba(248, 81, 73, 0.15)';
    case 'Different': return 'rgba(210, 153, 34, 0.15)';
    default: return 'transparent';
  }
};

const getStatusColor = (status: DiffItem['status']) => {
  switch(status) {
    case 'Identical': return 'var(--success-color)';
    case 'OnlyInSource': return 'var(--accent-color)';
    case 'OnlyInTarget': return 'var(--error-color)';
    case 'Different': return 'var(--warning-color)';
    default: return 'var(--text-primary)';
  }
};

const getRiskBg = (risk: DiffItem['riskLevel']) => {
  switch(risk) {
    case 'High': return 'rgba(239, 68, 68, 0.25)';
    case 'Medium': return 'rgba(245, 158, 11, 0.2)';
    case 'Low': return 'rgba(56, 189, 248, 0.15)';
    default: return 'transparent';
  }
};

const getRiskColor = (risk: DiffItem['riskLevel']) => {
  switch(risk) {
    case 'High': return '#ef4444';
    case 'Medium': return '#f59e0b';
    case 'Low': return '#38bdf8';
    default: return 'var(--text-secondary)';
  }
};

const getEnvBadgeBg = (env: EnvironmentType) => {
  switch(env) {
    case 'Development': return 'rgba(46, 160, 67, 0.2)';
    case 'Testing': return 'rgba(56, 189, 248, 0.2)';
    case 'Staging': return 'rgba(245, 158, 11, 0.2)';
    case 'Production': return 'rgba(239, 68, 68, 0.2)';
  }
};

const getEnvBadgeColor = (env: EnvironmentType) => {
  switch(env) {
    case 'Development': return '#2ea043';
    case 'Testing': return '#38bdf8';
    case 'Staging': return '#f59e0b';
    case 'Production': return '#ef4444';
  }
};
