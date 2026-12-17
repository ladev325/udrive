import { useCallback, useEffect, useRef, useState } from 'react';

import { translations } from './data/translations';
import AuthScreen from './components/AuthScreen';
import Sidebar from './components/Sidebar';
import Header from './components/Header';
import ToastStack from './components/Toast';
import useToasts from './hooks/useToasts';
import useNotes from './hooks/useNotes';

import FilesTab from './components/Tabs/FilesTab';
import PhotosTab from './components/Tabs/PhotosTab';
import SavedTab from './components/Tabs/SavedTab';
import NotesTab from './components/Tabs/NotesTab';
import TrashTab from './components/Tabs/TrashTab';
import VaultTab from './components/Tabs/VaultTab';
import SettingsTab from './components/Tabs/SettingsTab';

import UploadModal from './components/Modals/UploadModal';
import VaultSetupModal from './components/Modals/VaultSetupModal';

import { fetchSession, signOut } from './utils/auth';
import { checkUpload, getStorage, UNAUTHORIZED_EVENT, uploadFile } from './utils/api';
import { driveErrorMessage, setDriveLimits } from './utils/driveErrors';
import { interpolate } from './utils/i18n';
import { uid } from './utils/formatters';
import { getVaultConfig } from './utils/vault';
import { accentColorOf, normalizeAccent } from './utils/accent';
import Icon, { LogoMark } from './components/Icon';

const ALLOWED_TABS = ['files', 'photos', 'saved', 'trash', 'notes', 'vault', 'settings'];
const MOBILE_NAV = ['files', 'photos', 'saved', 'notes'];

function Brand() {
  return (
    <div className="brand-lockup">
      <span className="brand-mark">
        <LogoMark size={17} />
      </span>
      <span className="brand-word">
        UDrive
      </span>
    </div>
  );
}

function LoadingScreen({ t }) {
  return (
    <div className="app-loading">
      <Brand />
      <span className="loading-mark">
        <Icon name="loader" size={24} className="spin" />
      </span>
      <p>{t.common.loading}</p>
    </div>
  );
}

function MobileTabBar({ activeTab, onNavigate, onOpenMenu, t }) {
  return (
    <nav className="mobile-tabbar" aria-label={t.nav.menu}>
      {MOBILE_NAV.map((tab) => {
        const icons = { files: 'folder', photos: 'image', saved: 'star', notes: 'notes' };
        return (
          <button
            key={tab}
            type="button"
            className={activeTab === tab ? 'active' : ''}
            onClick={() => onNavigate(tab)}
          >
            <Icon name={icons[tab]} size={20} />
            <span>{t.nav[tab]}</span>
          </button>
        );
      })}
      <button
        type="button"
        className={!MOBILE_NAV.includes(activeTab) ? 'active' : ''}
        onClick={onOpenMenu}
      >
        <Icon name="menu" size={20} />
        <span>{t.nav.menu}</span>
      </button>
    </nav>
  );
}

function MainDashboard({ user, lang, setLang, accentColor, setAccentColor, t, onLogout, onAccountDeleted }) {
  const [activeTab, setActiveTab] = useState(() => {
    const stored = localStorage.getItem('nexus_tab');
    if (stored === 'messages') return 'notes';
    return ALLOWED_TABS.includes(stored) ? stored : 'files';
  });
  const [searchQuery, setSearchQuery] = useState('');
  const [sidebarOpen, setSidebarOpen] = useState(false);
  const [showUpload, setShowUpload] = useState(false);
  const [showVaultSetup, setShowVaultSetup] = useState(false);
  const [notesCreateSignal, setNotesCreateSignal] = useState(0);
  const [newFolderSignal, setNewFolderSignal] = useState(0);
  // null = no vault yet; otherwise the server-side vault config (salt + password check).
  const [vaultConfig, setVaultConfig] = useState(null);

  // Drive: storage numbers for the sidebar, the open folder, and a counter that makes tabs reload.
  const [storage, setStorage] = useState({ used: 0, quota: 0, maxFileSize: 0, savedCount: 0, trashCount: 0 });
  const [folderId, setFolderId] = useState(null);
  const [driveVersion, setDriveVersion] = useState(0);
  const [uploads, setUploads] = useState([]);
  const [isLoaded, setIsLoaded] = useState(false);
  const { toasts, notify, dismiss } = useToasts();
  const uploadControllers = useRef(new Map());
  const handleNotesError = useCallback(() => notify(t.notes.saveError, 'error'), [notify, t.notes.saveError]);
  const notesStore = useNotes({ onError: handleNotesError });
  const { load: loadNotes } = notesStore;

  const refreshStorage = useCallback(async () => {
    try {
      const next = await getStorage();
      setDriveLimits(next);
      setStorage(next);
    } catch {
      // the sidebar keeps the previous numbers
    }
  }, []);

  const handleDriveChanged = useCallback(() => {
    setDriveVersion((value) => value + 1);
    refreshStorage();
  }, [refreshStorage]);

  useEffect(() => {
    let mounted = true;
    localStorage.removeItem(`nexus_notes_${user.id}`);
    const loadData = async () => {
      try {
        const [serverVault] = await Promise.all([getVaultConfig(), refreshStorage(), loadNotes()]);
        if (!mounted) return;
        setVaultConfig(serverVault);
        if (!serverVault && !localStorage.getItem(`nexus_vault_prompt_${user.id}`)) setShowVaultSetup(true);
      } catch (error) {
        console.error('Could not load data from the server:', error);
        if (mounted) notify(t.auth.genericError, 'error');
      } finally {
        if (mounted) setIsLoaded(true);
      }
    };
    loadData();
    return () => {
      mounted = false;
    };
    // Loads once per user; notify/t are only used for the error toast.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [user.id]);

  useEffect(() => localStorage.setItem('nexus_tab', activeTab), [activeTab]);

  useEffect(() => {
    document.documentElement.lang = lang === 'ua' ? 'uk' : lang;
  }, [lang]);

  useEffect(() => {
    if (!sidebarOpen) return undefined;
    const previousOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    const handleKey = (event) => {
      if (event.key === 'Escape') setSidebarOpen(false);
    };
    document.addEventListener('keydown', handleKey);
    return () => {
      document.body.style.overflow = previousOverflow;
      document.removeEventListener('keydown', handleKey);
    };
  }, [sidebarOpen]);

  useEffect(() => {
    const desktopQuery = window.matchMedia('(min-width: 992px)');
    const handleDesktop = () => {
      if (desktopQuery.matches) setSidebarOpen(false);
    };
    desktopQuery.addEventListener('change', handleDesktop);
    return () => desktopQuery.removeEventListener('change', handleDesktop);
  }, []);

  const handleNavigate = useCallback((tab) => {
    setActiveTab(tab);
    setSearchQuery('');
    setSidebarOpen(false);
    window.scrollTo({ top: 0, behavior: 'smooth' });
  }, []);

  const handleOpenFolder = useCallback((id) => {
    setFolderId(id || null);
    setSearchQuery('');
  }, []);

  const handleNotesSignalHandled = useCallback(() => setNotesCreateSignal(0), []);
  const handleNewFolderSignalHandled = useCallback(() => setNewFolderSignal(0), []);

  // Uploads files one by one into a folder. The server first confirms that they fit
  // (max file size and the user's quota), so nothing is sent when they can't.
  const uploadFiles = useCallback(
    async (fileList, parentId) => {
      const files = Array.from(fileList || []);
      if (files.length === 0) return;
      try {
        await checkUpload(files.map((file) => file.size));
      } catch (error) {
        notify(driveErrorMessage(t, error), 'error');
        return;
      }

      const batch = files.map((file) => ({ id: uid('up'), file, name: file.name, progress: 0, status: 'queued' }));
      batch.forEach((entry) => uploadControllers.current.set(entry.id, new AbortController()));
      setUploads((current) => [...current, ...batch]);
      const update = (id, patch) =>
        setUploads((current) => current.map((entry) => (entry.id === id ? { ...entry, ...patch } : entry)));

      let done = 0;
      for (const entry of batch) {
        const controller = uploadControllers.current.get(entry.id);
        if (!controller || controller.signal.aborted) {
          uploadControllers.current.delete(entry.id);
          continue;
        }
        update(entry.id, { status: 'uploading' });
        try {
          await uploadFile(entry.file, parentId, {
            onProgress: (progress) => update(entry.id, { progress }),
            signal: controller.signal,
          });
          update(entry.id, { status: 'done', progress: 1 });
          done += 1;
          handleDriveChanged();
        } catch (error) {
          if (controller.signal.aborted) {
            handleDriveChanged();
          } else {
            update(entry.id, { status: 'error', error: driveErrorMessage(t, error) });
            notify(`${entry.name}: ${driveErrorMessage(t, error)}`, 'error');
          }
        } finally {
          uploadControllers.current.delete(entry.id);
        }
      }
      if (done > 0) {
        notify(done === 1 ? t.toast.uploaded : interpolate(t.drive.uploadedMany, { count: done }), 'success');
      }
      // Finished entries disappear after a moment; failed ones stay until dismissed.
      window.setTimeout(() => {
        const ids = new Set(batch.map((entry) => entry.id));
        setUploads((current) => current.filter((entry) => !(ids.has(entry.id) && entry.status === 'done')));
      }, 2500);
    },
    [notify, t, handleDriveChanged],
  );

  const dismissUpload = useCallback(
    (id) => setUploads((current) => current.filter((entry) => entry.id !== id)),
    [],
  );

  const cancelUpload = useCallback((id) => {
    uploadControllers.current.get(id)?.abort();
    setUploads((current) => current.filter((entry) => entry.id !== id));
  }, []);

  // The new vault stays locked: its password is asked again when the vault tab is opened.
  const handleVaultSetupCreated = (_key, config) => {
    localStorage.setItem(`nexus_vault_prompt_${user.id}`, '1');
    setVaultConfig(config);
    setShowVaultSetup(false);
    notify(t.vault.setupDone, 'success');
  };

  const handleVaultSetupSkip = () => {
    localStorage.setItem(`nexus_vault_prompt_${user.id}`, '1');
    setShowVaultSetup(false);
    notify(t.toast.vaultLater, 'info');
  };

  const driveProps = {
    t,
    lang,
    notify,
    searchQuery,
    onClearSearch: () => setSearchQuery(''),
    driveVersion,
    onDriveChanged: handleDriveChanged,
  };

  if (!isLoaded) return <LoadingScreen t={t} />;

  return (
    <div className="app-shell">
      <Sidebar
        activeTab={activeTab}
        onNavigate={handleNavigate}
        t={t}
        user={user}
        savedCount={storage.savedCount}
        trashCount={storage.trashCount}
        notesCount={notesStore.notes.length}
        usedBytes={storage.used}
        quotaBytes={storage.quota}
        onQuickUpload={() => {
          setActiveTab('files');
          setShowUpload(true);
          setSidebarOpen(false);
        }}
        onNewFolder={() => {
          setActiveTab('files');
          setSearchQuery('');
          setNewFolderSignal((value) => value + 1);
          setSidebarOpen(false);
        }}
        onNewNote={() => {
          setActiveTab('notes');
          setSearchQuery('');
          setNotesCreateSignal((value) => value + 1);
          setSidebarOpen(false);
        }}
        isOpen={sidebarOpen}
        onClose={() => setSidebarOpen(false)}
      />

      <button
        type="button"
        className={`sidebar-backdrop ${sidebarOpen ? 'show' : ''}`}
        onClick={() => setSidebarOpen(false)}
        aria-label={t.nav.closeMenu}
        tabIndex={sidebarOpen ? 0 : -1}
      />

      <div className="app-main">
        <Header
          activeTab={activeTab}
          searchQuery={searchQuery}
          setSearchQuery={setSearchQuery}
          t={t}
          user={user}
          onLogout={onLogout}
          onOpenMenu={() => setSidebarOpen(true)}
          onNavigate={handleNavigate}
        />

        <main className="page-content">
          <div className="tab-animate" key={activeTab}>
            {activeTab === 'files' && (
              <FilesTab
                {...driveProps}
                folderId={folderId}
                onOpenFolder={handleOpenFolder}
                onUpload={uploadFiles}
                onOpenUploadModal={() => setShowUpload(true)}
                uploads={uploads}
                onDismissUpload={dismissUpload}
                onCancelUpload={cancelUpload}
                newFolderSignal={newFolderSignal}
                onNewFolderSignalHandled={handleNewFolderSignalHandled}
              />
            )}
            {activeTab === 'photos' && <PhotosTab {...driveProps} />}
            {activeTab === 'saved' && <SavedTab {...driveProps} />}
            {activeTab === 'trash' && <TrashTab {...driveProps} />}
            {activeTab === 'notes' && (
              <NotesTab
                notes={notesStore.notes}
                saving={notesStore.saving}
                onCreate={notesStore.create}
                onUpdate={notesStore.update}
                onRemove={notesStore.remove}
                t={t}
                lang={lang}
                searchQuery={searchQuery}
                onClearSearch={() => setSearchQuery('')}
                notify={notify}
                createSignal={notesCreateSignal}
                onCreateSignalHandled={handleNotesSignalHandled}
              />
            )}
            {activeTab === 'vault' && (
              <VaultTab
                vaultConfig={vaultConfig}
                setVaultConfig={setVaultConfig}
                onStorageChanged={refreshStorage}
                t={t}
                lang={lang}
                notify={notify}
              />
            )}
            {activeTab === 'settings' && (
              <SettingsTab
                user={user}
                lang={lang}
                setLang={setLang}
                accentColor={accentColor}
                setAccentColor={setAccentColor}
                t={t}
                onLogout={onLogout}
                onAccountDeleted={onAccountDeleted}
                onNavigate={handleNavigate}
                vaultConfigured={Boolean(vaultConfig)}
              />
            )}
          </div>
        </main>
      </div>

      <MobileTabBar
        activeTab={activeTab}
        onNavigate={handleNavigate}
        onOpenMenu={() => setSidebarOpen(true)}
        t={t}
      />

      {showUpload && (
        <UploadModal
          t={t}
          onClose={() => setShowUpload(false)}
          onUpload={(files) => uploadFiles(files, folderId)}
        />
      )}

      {showVaultSetup && (
        <VaultSetupModal
          t={t}
          onClose={handleVaultSetupSkip}
          onCreated={handleVaultSetupCreated}
        />
      )}

      <ToastStack toasts={toasts} onDismiss={dismiss} closeLabel={t.common.close} />
    </div>
  );
}

export default function App() {
  const [lang, setLang] = useState(() => {
    const stored = localStorage.getItem('nexus_lang');
    return ['en', 'ua', 'ru'].includes(stored) ? stored : 'en';
  });
  const [accentColor, setAccentColor] = useState(() => normalizeAccent(localStorage.getItem('nexus_accent')));
  const [user, setUser] = useState(undefined);

  const t = translations[lang] || translations.en;

  useEffect(() => {
    localStorage.setItem('nexus_lang', lang);
    document.documentElement.lang = lang === 'ua' ? 'uk' : lang;
  }, [lang]);

  useEffect(() => {
    localStorage.setItem('nexus_accent', accentColor);
    document.documentElement.style.setProperty('--accent-tint', accentColor);
    document.documentElement.style.setProperty('--accent', accentColorOf(accentColor));
  }, [accentColor]);

  useEffect(() => {
    document.title = `${t.common.appName}${t.common.appSuffix}`;
  }, [t]);

  useEffect(() => {
    let mounted = true;
    fetchSession()
      .then((sessionUser) => mounted && setUser(sessionUser))
      .catch(() => mounted && setUser(null));
    const handleUnauthorized = () => setUser(null);
    window.addEventListener(UNAUTHORIZED_EVENT, handleUnauthorized);
    return () => {
      mounted = false;
      window.removeEventListener(UNAUTHORIZED_EVENT, handleUnauthorized);
    };
  }, []);

  const handleLogin = (nextUser) => {
    setUser(nextUser);
  };

  const handleLogout = () => {
    signOut();
    localStorage.removeItem('nexus_tab');
    setUser(null);
  };

  const handleAccountDeleted = () => {
    localStorage.removeItem('nexus_tab');
    localStorage.removeItem(`nexus_vault_prompt_${user.id}`);
    setUser(null);
  };

  if (user === undefined) return <LoadingScreen t={t} />;

  if (!user) {
    return (
      <AuthScreen
        lang={lang}
        setLang={setLang}
        t={t}
        onLogin={handleLogin}
      />
    );
  }

  return (
    <MainDashboard
      user={user}
      lang={lang}
      setLang={setLang}
      accentColor={accentColor}
      setAccentColor={setAccentColor}
      t={t}
      onLogout={handleLogout}
      onAccountDeleted={handleAccountDeleted}
    />
  );
}
