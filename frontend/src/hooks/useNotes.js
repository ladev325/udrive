import { useCallback, useEffect, useRef, useState } from 'react';
import { createNote, deleteNote, listNotes, updateNote } from '../utils/api';

const SAVE_DELAY = 600;
// Browsers refuse keepalive requests with bodies over 64 KB.
const KEEPALIVE_LIMIT = 60000;

// Notes live on the server. Edits show up at once and are sent after a short pause, per note,
// so typing doesn't send a request for every key.
export default function useNotes({ onError } = {}) {
  const [notes, setNotes] = useState([]);
  const [saving, setSaving] = useState(false);
  const pending = useRef(new Map());
  const inFlight = useRef(0);
  const onErrorRef = useRef(onError);

  useEffect(() => {
    onErrorRef.current = onError;
  }, [onError]);

  const refreshSaving = useCallback(() => {
    setSaving(pending.current.size > 0 || inFlight.current > 0);
  }, []);

  const flush = useCallback(
    async (id, { keepalive = false } = {}) => {
      const entry = pending.current.get(id);
      if (!entry) return;
      window.clearTimeout(entry.timer);
      pending.current.delete(id);
      inFlight.current += 1;
      refreshSaving();
      try {
        const useKeepalive = keepalive && JSON.stringify(entry.patch).length < KEEPALIVE_LIMIT;
        const saved = await updateNote(id, entry.patch, { keepalive: useKeepalive });
        if (saved) {
          setNotes((current) =>
            current.map((note) => (note.id === id ? { ...note, updatedAt: saved.updatedAt } : note)),
          );
        }
      } catch (error) {
        onErrorRef.current?.(error);
      } finally {
        inFlight.current -= 1;
        refreshSaving();
      }
    },
    [refreshSaving],
  );

  const flushAll = useCallback(
    (options) => {
      [...pending.current.keys()].forEach((id) => flush(id, options));
    },
    [flush],
  );

  useEffect(() => {
    const handlePageHide = () => flushAll({ keepalive: true });
    window.addEventListener('pagehide', handlePageHide);
    return () => {
      window.removeEventListener('pagehide', handlePageHide);
      flushAll({ keepalive: true });
    };
  }, [flushAll]);

  const load = useCallback(async () => {
    setNotes(await listNotes());
  }, []);

  const create = useCallback(async (fields) => {
    try {
      const note = await createNote(fields);
      setNotes((current) => [note, ...current]);
      return note;
    } catch (error) {
      onErrorRef.current?.(error);
      return null;
    }
  }, []);

  const update = useCallback(
    (id, patch) => {
      setNotes((current) =>
        current.map((note) => (note.id === id ? { ...note, ...patch, updatedAt: Date.now() } : note)),
      );
      const entry = pending.current.get(id) || { patch: {}, timer: null };
      window.clearTimeout(entry.timer);
      entry.patch = { ...entry.patch, ...patch };
      entry.timer = window.setTimeout(() => flush(id), SAVE_DELAY);
      pending.current.set(id, entry);
      refreshSaving();
    },
    [flush, refreshSaving],
  );

  const remove = useCallback(
    async (id) => {
      const entry = pending.current.get(id);
      if (entry) {
        window.clearTimeout(entry.timer);
        pending.current.delete(id);
        refreshSaving();
      }
      try {
        await deleteNote(id);
        setNotes((current) => current.filter((note) => note.id !== id));
        return true;
      } catch (error) {
        onErrorRef.current?.(error);
        return false;
      }
    },
    [refreshSaving],
  );

  return { notes, saving, load, create, update, remove };
}
