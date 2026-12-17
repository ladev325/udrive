import { useState } from 'react';
import Icon from '../Icon';
import Modal from '../Modal';
import { deleteAccount } from '../../utils/auth';

// Deleting the account is irreversible, so the user has to type their username first.
export default function DeleteAccountDialog({ user, t, onDeleted, onClose }) {
  const [value, setValue] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  const matches = value.trim().toLowerCase() === user.username.toLowerCase();

  const handleSubmit = async (event) => {
    event.preventDefault();
    if (!matches || busy) return;
    setBusy(true);
    setError('');
    try {
      await deleteAccount(value.trim());
      onDeleted();
    } catch {
      setError(t.settings.deleteAccountError);
      setBusy(false);
    }
  };

  return (
    <Modal
      title={t.settings.deleteAccountTitle}
      onClose={busy ? undefined : onClose}
      closeLabel={t.common.close}
      size="sm"
      icon={<Icon name="alert" size={20} />}
      footer={
        <>
          <button type="button" className="btn btn-ghost" onClick={onClose} disabled={busy}>
            {t.common.cancel}
          </button>
          <button type="submit" form="delete-account-form" className="btn btn-danger" disabled={!matches || busy}>
            {busy && <Icon name="loader" size={16} className="spin" />}
            {t.settings.deleteAccountButton}
          </button>
        </>
      }
    >
      <form id="delete-account-form" onSubmit={handleSubmit}>
        <p className="confirm-text">{t.settings.deleteAccountText}</p>
        <label className="field">
          <span className="field-label">
            {t.settings.deleteAccountConfirm.replace('{username}', user.username)}
          </span>
          <input
            className="form-control"
            value={value}
            onChange={(event) => setValue(event.target.value)}
            placeholder={user.username}
            autoComplete="off"
            spellCheck={false}
            autoFocus
          />
        </label>
        {error && <p className="form-error" role="alert">{error}</p>}
      </form>
    </Modal>
  );
}
