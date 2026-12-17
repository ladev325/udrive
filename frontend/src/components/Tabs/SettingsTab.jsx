import { useState } from 'react';
import Icon from '../Icon';
import TabHeader from '../TabHeader';
import DeleteAccountDialog from '../Modals/DeleteAccountDialog';
import { formatDate, initials } from '../../utils/formatters';
import { LANGUAGES } from '../../utils/i18n';
import { ACCENTS } from '../../utils/accent';
import ladev325Avatar from '../../assets/developers/ladev325.jpg';
import dangerNNAvatar from '../../assets/developers/dangerNN.jpg';

const DEVELOPERS = [
  { name: 'ladev325', avatar: ladev325Avatar },
  { name: 'dangerNN', avatar: dangerNNAvatar },
];

export default function SettingsTab({
  user,
  lang,
  setLang,
  accentColor,
  setAccentColor,
  t,
  onLogout,
  onAccountDeleted,
  onNavigate,
  vaultConfigured,
}) {
  const [confirmDelete, setConfirmDelete] = useState(false);

  return (
    <section className="glass-panel tab-panel settings-panel">
      <TabHeader
        icon="settings"
        title={t.settings.title}
        subtitle={t.settings.subtitle}
      />

      <div className="settings-grid">
        <section className="settings-card profile-card">
          <span className="settings-card-icon">
            <Icon name="user" size={20} />
          </span>
          <div className="settings-card-head">
            <h3>{t.settings.profile}</h3>
            <p>{t.settings.profileText}</p>
          </div>
          <div className="profile-hero">
            <span className="avatar avatar-xl">{initials(user.name, user.email)}</span>
            <div>
              <strong>{user.name || user.email.split('@')[0]}</strong>
              <span>{user.email}</span>
              <span className="provider-chip">
                {user.provider === 'google' ? <Icon name="globe" size={13} /> : <Icon name="mail" size={13} />}
                {user.provider === 'google' ? t.settings.viaGoogle : t.settings.viaEmail}
              </span>
            </div>
          </div>
          <dl className="settings-list">
            <div>
              <dt>{t.settings.name}</dt>
              <dd>{user.name || '—'}</dd>
            </div>
            <div>
              <dt>{t.settings.email}</dt>
              <dd>{user.email}</dd>
            </div>
            <div>
              <dt>{t.settings.provider}</dt>
              <dd>{user.provider === 'google' ? t.settings.viaGoogle : t.settings.viaEmail}</dd>
            </div>
            <div>
              <dt>{t.settings.memberSince.replace(' {date}', '')}</dt>
              <dd>{formatDate(user.createdAt, lang, false)}</dd>
            </div>
          </dl>
        </section>

        <section className="settings-card">
          <span className="settings-card-icon">
            <Icon name="palette" size={20} />
          </span>
          <div className="settings-card-head">
            <h3>{t.settings.preferences}</h3>
            <p>{t.settings.languageText}</p>
          </div>
          <div className="settings-block">
            <span className="settings-label">{t.settings.language}</span>
            <div className="language-grid">
              {LANGUAGES.map((language) => (
                <button
                  key={language.code}
                  type="button"
                  className={`language-option ${lang === language.code ? 'active' : ''}`}
                  onClick={() => setLang(language.code)}
                >
                  <span>
                    <strong>{t.settings.languageNames[language.code]}</strong>
                    <small>{language.short}</small>
                  </span>
                  {lang === language.code && <Icon name="check" size={16} />}
                </button>
              ))}
            </div>
          </div>
          <div className="settings-block">
            <span className="settings-label">{t.settings.accent}</span>
            <p className="settings-hint">{t.settings.accentText}</p>
            <div className="accent-row">
              {ACCENTS.map(({ tint, color }) => (
                <button
                  key={tint}
                  type="button"
                  className={`accent-swatch ${accentColor === tint ? 'active' : ''}`}
                  style={{ background: color }}
                  onClick={() => setAccentColor(tint)}
                  aria-label={`${t.settings.accent}: ${color}`}
                  title={color}
                >
                  {accentColor === tint && <Icon name="check" size={16} />}
                </button>
              ))}
            </div>
          </div>
        </section>

        <section className="settings-card">
          <span className="settings-card-icon">
            <Icon name="shield" size={20} />
          </span>
          <div className="settings-card-head">
            <h3>{t.settings.security}</h3>
            <p>{t.settings.securityText}</p>
          </div>
          <div className={`vault-status-box ${vaultConfigured ? 'on' : ''}`}>
            <span className="vault-status-icon">
              <Icon name={vaultConfigured ? 'lock' : 'shield'} size={20} />
            </span>
            <div>
              <strong>{vaultConfigured ? t.settings.vaultEnabled : t.settings.vaultDisabled}</strong>
              <p>{vaultConfigured ? t.settings.vaultEnabledText : t.settings.vaultDisabledText}</p>
            </div>
            <span className={`status-dot ${vaultConfigured ? 'on' : ''}`} />
          </div>
          <button type="button" className="btn btn-outline-soft" onClick={() => onNavigate('vault')}>
            <Icon name="arrowRight" size={17} />
            {vaultConfigured ? t.settings.manageVault : t.settings.setupVault}
          </button>
        </section>


        <section className="settings-card">
          <span className="settings-card-icon">
            <Icon name="sparkles" size={20} />
          </span>
          <div className="settings-card-head">
            <h3>{t.settings.about}</h3>
            <p>{t.settings.aboutText}</p>
          </div>
          <div className="about-devs">
            <span className="about-devs-label">{t.settings.developers}:</span>
            <div className="about-devs-list">
              {DEVELOPERS.map((dev) => (
                <span className="about-dev" key={dev.name}>
                  <strong>{dev.name}</strong>
                  <img src={dev.avatar} alt={dev.name} width="44" height="44" loading="lazy" />
                </span>
              ))}
            </div>
          </div>
        </section>

        <section className="settings-card">
          <span className="settings-card-icon danger">
            <Icon name="logout" size={20} />
          </span>
          <div className="settings-card-head">
            <h3>{t.settings.account}</h3>
            <p>{t.settings.accountText}</p>
          </div>
          <button type="button" className="btn btn-danger-soft" onClick={onLogout}>
            <Icon name="logout" size={17} />
            {t.settings.signOut}
          </button>
          <p className="settings-local-note">{t.settings.signOutText}</p>
          <button type="button" className="btn btn-danger-soft account-delete-btn" onClick={() => setConfirmDelete(true)}>
            <Icon name="trash" size={17} />
            {t.settings.deleteAccount}
          </button>
        </section>
      </div>

      {confirmDelete && (
        <DeleteAccountDialog
          user={user}
          t={t}
          onDeleted={onAccountDeleted}
          onClose={() => setConfirmDelete(false)}
        />
      )}
    </section>
  );
}
