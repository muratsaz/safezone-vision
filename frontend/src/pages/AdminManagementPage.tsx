import React, { useCallback, useEffect, useState } from 'react';
import { Building2, Camera, Edit3, Plus, Power, Trash2, Users, X } from 'lucide-react';
import { camerasApi, sitesApi, usersApi } from '../api/endpoints';
import { ApiError } from '../api/httpClient';
import type {
  CameraDto,
  CameraSourceType,
  RoleDto,
  SiteDto,
  UserDto,
} from '../types/api';
import { getCameraSourceTypeLabel, getRoleLabel } from '../utils/labels';

type AdminTab = 'sites' | 'cameras' | 'users';

export const AdminManagementPage: React.FC = () => {
  const [activeTab, setActiveTab] = useState<AdminTab>('sites');

  const [sites, setSites] = useState<SiteDto[]>([]);
  const [cameras, setCameras] = useState<CameraDto[]>([]);
  const [users, setUsers] = useState<UserDto[]>([]);
  const [roles, setRoles] = useState<RoleDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  // Site Modal
  const [siteModalOpen, setSiteModalOpen] = useState(false);
  const [editingSite, setEditingSite] = useState<SiteDto | null>(null);
  const [siteName, setSiteName] = useState('');
  const [siteActive, setSiteActive] = useState(true);

  // Camera Modal
  const [cameraModalOpen, setCameraModalOpen] = useState(false);
  const [editingCamera, setEditingCamera] = useState<CameraDto | null>(null);
  const [camSiteId, setCamSiteId] = useState('');
  const [camName, setCamName] = useState('');
  const [camSourceType, setCamSourceType] = useState<CameraSourceType>('Rtsp');
  const [camSourceUri, setCamSourceUri] = useState('');
  const [camActive, setCamActive] = useState(true);

  // User Modal
  const [userModalOpen, setUserModalOpen] = useState(false);
  const [editingUser, setEditingUser] = useState<UserDto | null>(null);
  const [userEmail, setUserEmail] = useState('');
  const [userFullName, setUserFullName] = useState('');
  const [userPassword, setUserPassword] = useState('');
  const [userRoles, setUserRoles] = useState<string[]>(['Viewer']);
  const [userActive, setUserActive] = useState(true);

  const [formError, setFormError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  const loadAll = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const [s, c, u, r] = await Promise.all([
        sitesApi.getAll(true),
        camerasApi.getAll({ includeInactive: true }),
        usersApi.getAll(),
        usersApi.getRoles(),
      ]);
      setSites(s);
      setCameras(c);
      setUsers(u);
      setRoles(r);
    } catch {
      setError('Yönetim verileri yüklenemedi.');
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void loadAll();
  }, [loadAll]);

  // --- Site Handlers ---
  const openCreateSite = () => {
    setEditingSite(null);
    setSiteName('');
    setSiteActive(true);
    setFormError(null);
    setSiteModalOpen(true);
  };

  const openEditSite = (site: SiteDto) => {
    setEditingSite(site);
    setSiteName(site.name);
    setSiteActive(site.isActive);
    setFormError(null);
    setSiteModalOpen(true);
  };

  const handleSaveSite = async (e: React.FormEvent) => {
    e.preventDefault();
    setSaving(true);
    setFormError(null);
    try {
      if (editingSite) {
        await sitesApi.update(editingSite.id, { name: siteName.trim(), isActive: siteActive });
      } else {
        await sitesApi.create({ name: siteName.trim(), isActive: siteActive });
      }
      setSiteModalOpen(false);
      await loadAll();
    } catch (err) {
      setFormError(err instanceof ApiError ? err.allErrorMessages.join(' ') : 'Tesis kaydedilemedi.');
    } finally {
      setSaving(false);
    }
  };

  const handleToggleSite = async (site: SiteDto) => {
    try {
      await sitesApi.update(site.id, { name: site.name, isActive: !site.isActive });
      await loadAll();
    } catch {
      setError('Tesis durumu güncellenemedi.');
    }
  };

  const handleDeleteSite = async (site: SiteDto) => {
    if (!window.confirm(`"${site.name}" tesisini silmek istediğinize emin misiniz?`)) return;
    try {
      await sitesApi.delete(site.id);
      await loadAll();
    } catch {
      setError('Tesis silinemedi.');
    }
  };

  // --- Camera Handlers ---
  const openCreateCamera = () => {
    setEditingCamera(null);
    setCamSiteId(sites[0]?.id ?? '');
    setCamName('');
    setCamSourceType('Rtsp');
    setCamSourceUri('');
    setCamActive(true);
    setFormError(null);
    setCameraModalOpen(true);
  };

  const openEditCamera = (cam: CameraDto) => {
    setEditingCamera(cam);
    setCamSiteId(cam.siteId);
    setCamName(cam.name);
    setCamSourceType(cam.sourceType);
    // Never pre-fill editable sourceUri with maskedSourceUri; leave blank unless Admin explicitly changes it
    setCamSourceUri('');
    setCamActive(cam.isActive);
    setFormError(null);
    setCameraModalOpen(true);
  };

  const handleSaveCamera = async (e: React.FormEvent) => {
    e.preventDefault();
    setSaving(true);
    setFormError(null);
    try {
      if (editingCamera) {
        const explicitNewUri = camSourceUri.trim();
        await camerasApi.update(editingCamera.id, {
          siteId: camSiteId,
          name: camName.trim(),
          sourceType: camSourceType,
          sourceUri: explicitNewUri.length > 0 ? explicitNewUri : null,
          isActive: camActive,
        });
      } else {
        await camerasApi.create({
          siteId: camSiteId,
          name: camName.trim(),
          sourceType: camSourceType,
          sourceUri: camSourceUri.trim(),
          isActive: camActive,
        });
      }
      setCameraModalOpen(false);
      await loadAll();
    } catch (err) {
      setFormError(err instanceof ApiError ? err.allErrorMessages.join(' ') : 'Kamera kaydedilemedi.');
    } finally {
      setSaving(false);
    }
  };

  const handleToggleCamera = async (cam: CameraDto) => {
    try {
      await camerasApi.update(cam.id, {
        siteId: cam.siteId,
        name: cam.name,
        sourceType: cam.sourceType,
        sourceUri: null,
        isActive: !cam.isActive,
      });
      await loadAll();
    } catch {
      setError('Kamera durumu güncellenemedi.');
    }
  };

  const handleDeleteCamera = async (cam: CameraDto) => {
    if (!window.confirm(`"${cam.name}" kamerasını silmek istediğinize emin misiniz?`)) return;
    try {
      await camerasApi.delete(cam.id);
      await loadAll();
    } catch {
      setError('Kamera silinemedi.');
    }
  };

  // --- User Handlers ---
  const openCreateUser = () => {
    setEditingUser(null);
    setUserEmail('');
    setUserFullName('');
    setUserPassword('');
    setUserRoles(['Viewer']);
    setUserActive(true);
    setFormError(null);
    setUserModalOpen(true);
  };

  const openEditUser = (u: UserDto) => {
    setEditingUser(u);
    setUserEmail(u.email);
    setUserFullName(u.fullName);
    setUserPassword('');
    setUserRoles([...u.roles]);
    setUserActive(u.isActive);
    setFormError(null);
    setUserModalOpen(true);
  };

  const toggleRoleSelection = (roleName: string) => {
    setUserRoles((prev) =>
      prev.includes(roleName) ? prev.filter((r) => r !== roleName) : [...prev, roleName]
    );
  };

  const handleSaveUser = async (e: React.FormEvent) => {
    e.preventDefault();
    if (userRoles.length === 0) {
      setFormError('En az bir rol seçilmelidir.');
      return;
    }
    setSaving(true);
    setFormError(null);
    try {
      if (editingUser) {
        await usersApi.update(editingUser.id, {
          fullName: userFullName.trim(),
          isActive: userActive,
          roles: userRoles,
          newPassword: userPassword.trim() || null,
        });
      } else {
        await usersApi.create({
          email: userEmail.trim(),
          fullName: userFullName.trim(),
          password: userPassword,
          roles: userRoles,
          isActive: userActive,
        });
      }
      setUserModalOpen(false);
      await loadAll();
    } catch (err) {
      setFormError(err instanceof ApiError ? err.allErrorMessages.join(' ') : 'Kullanıcı kaydedilemedi.');
    } finally {
      setSaving(false);
    }
  };

  const handleToggleUser = async (u: UserDto) => {
    try {
      await usersApi.update(u.id, {
        fullName: u.fullName,
        isActive: !u.isActive,
        roles: u.roles,
      });
      await loadAll();
    } catch {
      setError('Kullanıcı durumu güncellenemedi.');
    }
  };

  const handleDeleteUser = async (u: UserDto) => {
    if (!window.confirm(`"${u.fullName}" kullanıcısını silmek istediğinize emin misiniz?`)) return;
    try {
      await usersApi.delete(u.id);
      await loadAll();
    } catch {
      setError('Kullanıcı silinemedi.');
    }
  };

  const availableRoleNames = roles.length > 0 ? roles.map((r) => r.name) : ['Admin', 'SafetyOfficer', 'Viewer'];

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-xl font-bold text-slate-900 sm:text-2xl">Sistem Yönetimi</h1>
        <p className="mt-1 text-sm text-slate-500">
          Tesisleri, kameraları ve kullanıcı yetkilerini tek merkezden yönetin.
        </p>
      </div>

      {/* Tabs */}
      <div className="flex flex-wrap gap-2 border-b border-slate-200 pb-3">
        <button
          type="button"
          onClick={() => setActiveTab('sites')}
          className={`inline-flex items-center gap-2 rounded-lg px-4 py-2 text-xs font-semibold transition-colors ${
            activeTab === 'sites'
              ? 'bg-[#0f172a] text-white'
              : 'bg-white text-slate-700 hover:bg-slate-100'
          }`}
        >
          <Building2 className="h-4 w-4" />
          Tesisler ({sites.length})
        </button>
        <button
          type="button"
          onClick={() => setActiveTab('cameras')}
          className={`inline-flex items-center gap-2 rounded-lg px-4 py-2 text-xs font-semibold transition-colors ${
            activeTab === 'cameras'
              ? 'bg-[#0f172a] text-white'
              : 'bg-white text-slate-700 hover:bg-slate-100'
          }`}
        >
          <Camera className="h-4 w-4" />
          Kameralar ({cameras.length})
        </button>
        <button
          type="button"
          onClick={() => setActiveTab('users')}
          className={`inline-flex items-center gap-2 rounded-lg px-4 py-2 text-xs font-semibold transition-colors ${
            activeTab === 'users'
              ? 'bg-[#0f172a] text-white'
              : 'bg-white text-slate-700 hover:bg-slate-100'
          }`}
        >
          <Users className="h-4 w-4" />
          Kullanıcılar ({users.length})
        </button>
      </div>

      {error && (
        <div className="rounded-xl border border-red-200 bg-red-50 px-4 py-3 text-xs font-medium text-red-700">
          {error}
        </div>
      )}

      {loading ? (
        <div className="rounded-xl border border-slate-200 bg-white p-10 text-center text-sm text-slate-500">
          Veriler yükleniyor...
        </div>
      ) : (
        <>
          {/* SITES TAB */}
          {activeTab === 'sites' && (
            <div className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-2xs">
              <div className="flex items-center justify-between border-b border-slate-200 px-4 py-3.5">
                <h2 className="text-sm font-bold text-slate-900">Tesis Listesi</h2>
                <button
                  type="button"
                  onClick={openCreateSite}
                  className="inline-flex items-center gap-1.5 rounded-lg bg-[#0f172a] px-3 py-1.5 text-xs font-semibold text-white hover:bg-slate-800"
                >
                  <Plus className="h-3.5 w-3.5" />
                  Yeni Tesis
                </button>
              </div>
              <div className="overflow-x-auto">
                <table className="min-w-full divide-y divide-slate-200 text-left text-xs sm:text-sm">
                  <thead className="bg-slate-50 text-xs font-semibold text-slate-600 uppercase">
                    <tr>
                      <th className="px-4 py-3">Tesis Adı</th>
                      <th className="px-4 py-3">Aktif Kamera</th>
                      <th className="px-4 py-3">Durum</th>
                      <th className="px-4 py-3 text-right">İşlemler</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-100">
                    {sites.map((site) => (
                      <tr key={site.id} className="hover:bg-slate-50">
                        <td className="px-4 py-3 font-medium text-slate-900">{site.name}</td>
                        <td className="px-4 py-3 text-slate-600">{site.activeCameraCount}</td>
                        <td className="px-4 py-3">
                          <span
                            className={`inline-flex rounded-full px-2.5 py-0.5 text-xs font-semibold ${
                              site.isActive
                                ? 'bg-emerald-100 text-emerald-800'
                                : 'bg-slate-200 text-slate-600'
                            }`}
                          >
                            {site.isActive ? 'Aktif' : 'Pasif'}
                          </span>
                        </td>
                        <td className="px-4 py-3 text-right">
                          <div className="inline-flex items-center gap-1.5">
                            <button
                              type="button"
                              onClick={() => openEditSite(site)}
                              className="rounded-md border border-slate-200 p-1.5 text-slate-600 hover:bg-slate-100"
                              title="Düzenle"
                            >
                              <Edit3 className="h-3.5 w-3.5" />
                            </button>
                            <button
                              type="button"
                              onClick={() => void handleToggleSite(site)}
                              className="rounded-md border border-slate-200 p-1.5 text-slate-600 hover:bg-slate-100"
                              title={site.isActive ? 'Pasif Yap' : 'Aktif Yap'}
                            >
                              <Power className="h-3.5 w-3.5" />
                            </button>
                            <button
                              type="button"
                              onClick={() => void handleDeleteSite(site)}
                              className="rounded-md border border-red-200 p-1.5 text-red-600 hover:bg-red-50"
                              title="Sil"
                            >
                              <Trash2 className="h-3.5 w-3.5" />
                            </button>
                          </div>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          )}

          {/* CAMERAS TAB */}
          {activeTab === 'cameras' && (
            <div className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-2xs">
              <div className="flex items-center justify-between border-b border-slate-200 px-4 py-3.5">
                <h2 className="text-sm font-bold text-slate-900">Kamera Listesi</h2>
                <button
                  type="button"
                  onClick={openCreateCamera}
                  disabled={sites.length === 0}
                  className="inline-flex items-center gap-1.5 rounded-lg bg-[#0f172a] px-3 py-1.5 text-xs font-semibold text-white hover:bg-slate-800 disabled:opacity-50"
                >
                  <Plus className="h-3.5 w-3.5" />
                  Yeni Kamera
                </button>
              </div>
              <div className="overflow-x-auto">
                <table className="min-w-full divide-y divide-slate-200 text-left text-xs sm:text-sm">
                  <thead className="bg-slate-50 text-xs font-semibold text-slate-600 uppercase">
                    <tr>
                      <th className="px-4 py-3">Kamera Adı</th>
                      <th className="px-4 py-3">Tesis</th>
                      <th className="px-4 py-3">Kaynak Türü</th>
                      <th className="px-4 py-3">Maskelenmiş URI</th>
                      <th className="px-4 py-3">Durum</th>
                      <th className="px-4 py-3 text-right">İşlemler</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-100">
                    {cameras.map((cam) => (
                      <tr key={cam.id} className="hover:bg-slate-50">
                        <td className="px-4 py-3 font-medium text-slate-900">{cam.name}</td>
                        <td className="px-4 py-3 text-slate-600">{cam.siteName}</td>
                        <td className="px-4 py-3 text-slate-600">
                          {getCameraSourceTypeLabel(cam.sourceType)}
                        </td>
                        <td className="max-w-xs truncate px-4 py-3 font-mono text-xs text-slate-500">
                          {cam.maskedSourceUri}
                        </td>
                        <td className="px-4 py-3">
                          <span
                            className={`inline-flex rounded-full px-2.5 py-0.5 text-xs font-semibold ${
                              cam.isActive
                                ? 'bg-emerald-100 text-emerald-800'
                                : 'bg-slate-200 text-slate-600'
                            }`}
                          >
                            {cam.isActive ? 'Aktif' : 'Pasif'}
                          </span>
                        </td>
                        <td className="px-4 py-3 text-right">
                          <div className="inline-flex items-center gap-1.5">
                            <button
                              type="button"
                              onClick={() => openEditCamera(cam)}
                              className="rounded-md border border-slate-200 p-1.5 text-slate-600 hover:bg-slate-100"
                              title="Düzenle"
                            >
                              <Edit3 className="h-3.5 w-3.5" />
                            </button>
                            <button
                              type="button"
                              onClick={() => void handleToggleCamera(cam)}
                              className="rounded-md border border-slate-200 p-1.5 text-slate-600 hover:bg-slate-100"
                              title={cam.isActive ? 'Pasif Yap' : 'Aktif Yap'}
                            >
                              <Power className="h-3.5 w-3.5" />
                            </button>
                            <button
                              type="button"
                              onClick={() => void handleDeleteCamera(cam)}
                              className="rounded-md border border-red-200 p-1.5 text-red-600 hover:bg-red-50"
                              title="Sil"
                            >
                              <Trash2 className="h-3.5 w-3.5" />
                            </button>
                          </div>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          )}

          {/* USERS TAB */}
          {activeTab === 'users' && (
            <div className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-2xs">
              <div className="flex items-center justify-between border-b border-slate-200 px-4 py-3.5">
                <h2 className="text-sm font-bold text-slate-900">Kullanıcı Listesi</h2>
                <button
                  type="button"
                  onClick={openCreateUser}
                  className="inline-flex items-center gap-1.5 rounded-lg bg-[#0f172a] px-3 py-1.5 text-xs font-semibold text-white hover:bg-slate-800"
                >
                  <Plus className="h-3.5 w-3.5" />
                  Yeni Kullanıcı
                </button>
              </div>
              <div className="overflow-x-auto">
                <table className="min-w-full divide-y divide-slate-200 text-left text-xs sm:text-sm">
                  <thead className="bg-slate-50 text-xs font-semibold text-slate-600 uppercase">
                    <tr>
                      <th className="px-4 py-3">Ad Soyad</th>
                      <th className="px-4 py-3">E-posta</th>
                      <th className="px-4 py-3">Roller</th>
                      <th className="px-4 py-3">Durum</th>
                      <th className="px-4 py-3 text-right">İşlemler</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-100">
                    {users.map((u) => (
                      <tr key={u.id} className="hover:bg-slate-50">
                        <td className="px-4 py-3 font-medium text-slate-900">{u.fullName}</td>
                        <td className="px-4 py-3 text-slate-600">{u.email}</td>
                        <td className="px-4 py-3">
                          <div className="flex flex-wrap gap-1">
                            {u.roles.map((r) => (
                              <span
                                key={r}
                                className="rounded bg-slate-100 px-2 py-0.5 text-[11px] font-semibold text-slate-700"
                              >
                                {getRoleLabel(r)}
                              </span>
                            ))}
                          </div>
                        </td>
                        <td className="px-4 py-3">
                          <span
                            className={`inline-flex rounded-full px-2.5 py-0.5 text-xs font-semibold ${
                              u.isActive
                                ? 'bg-emerald-100 text-emerald-800'
                                : 'bg-slate-200 text-slate-600'
                            }`}
                          >
                            {u.isActive ? 'Aktif' : 'Pasif'}
                          </span>
                        </td>
                        <td className="px-4 py-3 text-right">
                          <div className="inline-flex items-center gap-1.5">
                            <button
                              type="button"
                              onClick={() => openEditUser(u)}
                              className="rounded-md border border-slate-200 p-1.5 text-slate-600 hover:bg-slate-100"
                              title="Düzenle"
                            >
                              <Edit3 className="h-3.5 w-3.5" />
                            </button>
                            <button
                              type="button"
                              onClick={() => void handleToggleUser(u)}
                              className="rounded-md border border-slate-200 p-1.5 text-slate-600 hover:bg-slate-100"
                              title={u.isActive ? 'Pasif Yap' : 'Aktif Yap'}
                            >
                              <Power className="h-3.5 w-3.5" />
                            </button>
                            <button
                              type="button"
                              onClick={() => void handleDeleteUser(u)}
                              className="rounded-md border border-red-200 p-1.5 text-red-600 hover:bg-red-50"
                              title="Sil"
                            >
                              <Trash2 className="h-3.5 w-3.5" />
                            </button>
                          </div>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          )}
        </>
      )}

      {/* SITE MODAL */}
      {siteModalOpen && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/60 p-4">
          <div className="w-full max-w-md rounded-2xl bg-white p-6 shadow-2xl">
            <div className="mb-4 flex items-center justify-between">
              <h3 className="text-base font-bold text-slate-900">
                {editingSite ? 'Tesis Düzenle' : 'Yeni Tesis Oluştur'}
              </h3>
              <button
                type="button"
                onClick={() => setSiteModalOpen(false)}
                className="rounded-lg p-1 text-slate-400 hover:bg-slate-100 hover:text-slate-700"
              >
                <X className="h-5 w-5" />
              </button>
            </div>

            <form onSubmit={handleSaveSite} className="space-y-4">
              <div>
                <label className="mb-1 block text-xs font-semibold text-slate-700">Tesis Adı</label>
                <input
                  type="text"
                  required
                  value={siteName}
                  onChange={(e) => setSiteName(e.target.value)}
                  className="w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:border-amber-500 focus:outline-none"
                />
              </div>

              <label className="flex items-center gap-2 text-xs font-medium text-slate-700">
                <input
                  type="checkbox"
                  checked={siteActive}
                  onChange={(e) => setSiteActive(e.target.checked)}
                  className="h-4 w-4 rounded border-slate-300 text-amber-500"
                />
                Tesis Aktif
              </label>

              {formError && (
                <div className="rounded-lg border border-red-200 bg-red-50 p-2.5 text-xs text-red-700">
                  {formError}
                </div>
              )}

              <div className="flex justify-end gap-2 pt-2">
                <button
                  type="button"
                  onClick={() => setSiteModalOpen(false)}
                  className="rounded-lg border border-slate-300 px-4 py-2 text-xs font-semibold text-slate-700 hover:bg-slate-50"
                >
                  İptal
                </button>
                <button
                  type="submit"
                  disabled={saving}
                  className="rounded-lg bg-[#0f172a] px-4 py-2 text-xs font-semibold text-white hover:bg-slate-800 disabled:opacity-50"
                >
                  {saving ? 'Kaydediliyor...' : 'Kaydet'}
                </button>
              </div>
            </form>
          </div>
        </div>
      )}

      {/* CAMERA MODAL */}
      {cameraModalOpen && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/60 p-4">
          <div className="w-full max-w-md rounded-2xl bg-white p-6 shadow-2xl">
            <div className="mb-4 flex items-center justify-between">
              <h3 className="text-base font-bold text-slate-900">
                {editingCamera ? 'Kamera Düzenle' : 'Yeni Kamera Oluştur'}
              </h3>
              <button
                type="button"
                onClick={() => setCameraModalOpen(false)}
                className="rounded-lg p-1 text-slate-400 hover:bg-slate-100 hover:text-slate-700"
              >
                <X className="h-5 w-5" />
              </button>
            </div>

            <form onSubmit={handleSaveCamera} className="space-y-4">
              <div>
                <label className="mb-1 block text-xs font-semibold text-slate-700">Tesis</label>
                <select
                  required
                  value={camSiteId}
                  onChange={(e) => setCamSiteId(e.target.value)}
                  className="w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:border-amber-500 focus:outline-none"
                >
                  {sites.map((s) => (
                    <option key={s.id} value={s.id}>
                      {s.name}
                    </option>
                  ))}
                </select>
              </div>

              <div>
                <label className="mb-1 block text-xs font-semibold text-slate-700">Kamera Adı</label>
                <input
                  type="text"
                  required
                  value={camName}
                  onChange={(e) => setCamName(e.target.value)}
                  className="w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:border-amber-500 focus:outline-none"
                />
              </div>

              <div>
                <label className="mb-1 block text-xs font-semibold text-slate-700">Kaynak Türü</label>
                <select
                  value={camSourceType}
                  onChange={(e) => setCamSourceType(e.target.value as CameraSourceType)}
                  className="w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:border-amber-500 focus:outline-none"
                >
                  <option value="Rtsp">RTSP Akışı</option>
                  <option value="VideoFile">Video Dosyası</option>
                  <option value="Webcam">Web Kamerası</option>
                </select>
              </div>

              {editingCamera && (
                <div>
                  <label className="mb-1 block text-xs font-semibold text-slate-600">
                    Kayıtlı Kaynak Adresi (Maskeli — Değiştirilmedikçe Korunur)
                  </label>
                  <div
                    data-testid="masked-source-uri-info"
                    className="break-all rounded-lg border border-slate-200 bg-slate-50 px-3 py-2 font-mono text-xs text-slate-600"
                  >
                    {editingCamera.maskedSourceUri}
                  </div>
                </div>
              )}

              <div>
                <label className="mb-1 block text-xs font-semibold text-slate-700">
                  {editingCamera ? 'Yeni Kaynak Adresi (İsteğe Bağlı)' : 'Kaynak URI / Dosya Yolu'}
                </label>
                <input
                  type="text"
                  required={!editingCamera}
                  value={camSourceUri}
                  onChange={(e) => setCamSourceUri(e.target.value)}
                  placeholder={
                    editingCamera
                      ? 'Mevcut adresi korumak için boş bırakın'
                      : 'rtsp://... veya video yolu'
                  }
                  className="w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:border-amber-500 focus:outline-none"
                />
              </div>

              <label className="flex items-center gap-2 text-xs font-medium text-slate-700">
                <input
                  type="checkbox"
                  checked={camActive}
                  onChange={(e) => setCamActive(e.target.checked)}
                  className="h-4 w-4 rounded border-slate-300 text-amber-500"
                />
                Kamera Aktif
              </label>

              {formError && (
                <div className="rounded-lg border border-red-200 bg-red-50 p-2.5 text-xs text-red-700">
                  {formError}
                </div>
              )}

              <div className="flex justify-end gap-2 pt-2">
                <button
                  type="button"
                  onClick={() => setCameraModalOpen(false)}
                  className="rounded-lg border border-slate-300 px-4 py-2 text-xs font-semibold text-slate-700 hover:bg-slate-50"
                >
                  İptal
                </button>
                <button
                  type="submit"
                  disabled={saving}
                  className="rounded-lg bg-[#0f172a] px-4 py-2 text-xs font-semibold text-white hover:bg-slate-800 disabled:opacity-50"
                >
                  {saving ? 'Kaydediliyor...' : 'Kaydet'}
                </button>
              </div>
            </form>
          </div>
        </div>
      )}

      {/* USER MODAL */}
      {userModalOpen && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/60 p-4">
          <div className="w-full max-w-md rounded-2xl bg-white p-6 shadow-2xl">
            <div className="mb-4 flex items-center justify-between">
              <h3 className="text-base font-bold text-slate-900">
                {editingUser ? 'Kullanıcı Düzenle' : 'Yeni Kullanıcı Oluştur'}
              </h3>
              <button
                type="button"
                onClick={() => setUserModalOpen(false)}
                className="rounded-lg p-1 text-slate-400 hover:bg-slate-100 hover:text-slate-700"
              >
                <X className="h-5 w-5" />
              </button>
            </div>

            <form onSubmit={handleSaveUser} className="space-y-4">
              {!editingUser && (
                <div>
                  <label className="mb-1 block text-xs font-semibold text-slate-700">E-posta</label>
                  <input
                    type="email"
                    required
                    value={userEmail}
                    onChange={(e) => setUserEmail(e.target.value)}
                    className="w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:border-amber-500 focus:outline-none"
                  />
                </div>
              )}

              <div>
                <label className="mb-1 block text-xs font-semibold text-slate-700">Ad Soyad</label>
                <input
                  type="text"
                  required
                  value={userFullName}
                  onChange={(e) => setUserFullName(e.target.value)}
                  className="w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:border-amber-500 focus:outline-none"
                />
              </div>

              <div>
                <label className="mb-1 block text-xs font-semibold text-slate-700">
                  {editingUser ? 'Yeni Şifre (Opsiyonel, en az 10 karakter)' : 'Şifre (En az 10 karakter)'}
                </label>
                <input
                  type="password"
                  required={!editingUser}
                  minLength={editingUser ? undefined : 10}
                  value={userPassword}
                  onChange={(e) => setUserPassword(e.target.value)}
                  className="w-full rounded-lg border border-slate-300 px-3 py-2 text-sm focus:border-amber-500 focus:outline-none"
                />
              </div>

              <div>
                <label className="mb-1.5 block text-xs font-semibold text-slate-700">Roller</label>
                <div className="space-y-1.5">
                  {availableRoleNames.map((roleName) => (
                    <label
                      key={roleName}
                      className="flex cursor-pointer items-center gap-2 text-xs text-slate-700"
                    >
                      <input
                        type="checkbox"
                        checked={userRoles.includes(roleName)}
                        onChange={() => toggleRoleSelection(roleName)}
                        className="h-4 w-4 rounded border-slate-300 text-amber-500"
                      />
                      <span>{getRoleLabel(roleName)}</span>
                    </label>
                  ))}
                </div>
              </div>

              <label className="flex items-center gap-2 text-xs font-medium text-slate-700">
                <input
                  type="checkbox"
                  checked={userActive}
                  onChange={(e) => setUserActive(e.target.checked)}
                  className="h-4 w-4 rounded border-slate-300 text-amber-500"
                />
                Kullanıcı Aktif
              </label>

              {formError && (
                <div className="rounded-lg border border-red-200 bg-red-50 p-2.5 text-xs text-red-700">
                  {formError}
                </div>
              )}

              <div className="flex justify-end gap-2 pt-2">
                <button
                  type="button"
                  onClick={() => setUserModalOpen(false)}
                  className="rounded-lg border border-slate-300 px-4 py-2 text-xs font-semibold text-slate-700 hover:bg-slate-50"
                >
                  İptal
                </button>
                <button
                  type="submit"
                  disabled={saving}
                  className="rounded-lg bg-[#0f172a] px-4 py-2 text-xs font-semibold text-white hover:bg-slate-800 disabled:opacity-50"
                >
                  {saving ? 'Kaydediliyor...' : 'Kaydet'}
                </button>
              </div>
            </form>
          </div>
        </div>
      )}
    </div>
  );
};
