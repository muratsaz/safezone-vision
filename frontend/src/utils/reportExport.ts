import { jsPDF } from 'jspdf';
import autoTable from 'jspdf-autotable';
import { violationsApi } from '../api/endpoints';
import type { ViolationEventDto, ViolationFilterParams } from '../types/api';
import {
  formatDateTimeTr,
  formatModelScore,
  getViolationStatusLabel,
  getViolationTypeLabel,
} from './labels';

export interface ReportFilterSummary {
  siteName?: string;
  cameraName?: string;
  fromDate?: string;
  toDate?: string;
  violationType?: string;
  status?: string;
}

export const DEFAULT_MAX_EXPORT_RECORDS = 50_000;

export class ExportLimitExceededError extends Error {
  public readonly totalCount: number;
  public readonly maxRecords: number;

  constructor(totalCount: number, maxRecords: number) {
    super(
      `Seçili filtrelere uyan ${totalCount.toLocaleString('tr-TR')} kayıt, teknik dışa aktarım sınırını (${maxRecords.toLocaleString('tr-TR')}) aşıyor. Eksik rapor oluşturulmadı; lütfen tarih aralığını veya filtreleri daraltın.`
    );
    this.name = 'ExportLimitExceededError';
    this.totalCount = totalCount;
    this.maxRecords = maxRecords;
  }
}

export interface FetchExportOptions {
  maxRecords?: number;
  pageSize?: number;
  fetchPage?: (params: ViolationFilterParams) => Promise<{
    items: ViolationEventDto[];
    totalCount: number;
    page: number;
    pageSize: number;
  }>;
}

export async function fetchAllFilteredViolations(
  filters: ViolationFilterParams,
  options?: FetchExportOptions
): Promise<ViolationEventDto[]> {
  const maxRecords = options?.maxRecords ?? DEFAULT_MAX_EXPORT_RECORDS;
  const pageSize = options?.pageSize ?? 100;
  const fetchPage = options?.fetchPage ?? ((p) => violationsApi.getPaged(p));

  const all: ViolationEventDto[] = [];
  let page = 1;
  let expectedTotal: number | null = null;

  while (true) {
    const result = await fetchPage({
      ...filters,
      page,
      pageSize,
    });

    if (expectedTotal === null) {
      expectedTotal = result.totalCount;
      if (expectedTotal > maxRecords) {
        throw new ExportLimitExceededError(expectedTotal, maxRecords);
      }
    }

    if (result.items.length === 0) {
      break;
    }

    all.push(...result.items);
    if (all.length >= expectedTotal) {
      break;
    }
    page += 1;
  }

  if (expectedTotal !== null && all.length < expectedTotal) {
    throw new Error(
      `Beklenen ${expectedTotal} kaydın yalnızca ${all.length} tanesi alınabildi. Eksik rapor oluşturulmadı; lütfen tekrar deneyin.`
    );
  }

  return all;
}

function escapeCsvCell(value: string | number | null | undefined): string {
  const str = value === null || value === undefined ? '' : String(value);
  if (str.includes('"') || str.includes(',') || str.includes(';') || str.includes('\n') || str.includes('\r')) {
    return `"${str.replace(/"/g, '""')}"`;
  }
  return str;
}

function triggerDownload(blob: Blob, filename: string): void {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = filename;
  document.body.appendChild(a);
  a.click();
  document.body.removeChild(a);
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

function getFileDateStamp(): string {
  const now = new Date();
  const y = now.getFullYear();
  const m = String(now.getMonth() + 1).padStart(2, '0');
  const d = String(now.getDate()).padStart(2, '0');
  const hh = String(now.getHours()).padStart(2, '0');
  const mm = String(now.getMinutes()).padStart(2, '0');
  return `${y}${m}${d}_${hh}${mm}`;
}

export function buildViolationsCsvContent(
  rows: ViolationEventDto[],
  summary: ReportFilterSummary
): string {
  const lines: string[] = [];
  lines.push(`# SafeZone Vision - İSG İhlal Raporu`);
  lines.push(`# Oluşturma Tarihi: ${formatDateTimeTr(new Date().toISOString())}`);
  lines.push(`# Tarih Aralığı: ${summary.fromDate || 'Başlangıç Yok'} - ${summary.toDate || 'Bitiş Yok'}`);
  lines.push(
    `# Filtreler: Tesis=${summary.siteName || 'Tümü'} | Kamera=${summary.cameraName || 'Tümü'} | Tür=${summary.violationType ? getViolationTypeLabel(summary.violationType) : 'Tümü'} | Durum=${summary.status ? getViolationStatusLabel(summary.status) : 'Tümü'}`
  );
  lines.push(`# Toplam Kayıt: ${rows.length}`);
  lines.push('');

  const headers = [
    'Olay ID',
    'Tarih / Saat',
    'Kamera',
    'İhlal Türü',
    'Tehlikeli Bölge',
    'Model Skoru',
    'Durum',
    'İnceleyen',
    'İnceleme Tarihi',
    'İnceleme Notları',
  ];
  lines.push(headers.map(escapeCsvCell).join(';'));

  for (const row of rows) {
    const cameraLabel = row.cameraIsDeleted ? `${row.cameraName} (Silinmiş)` : row.cameraName;
    const zoneLabel = row.dangerZoneName
      ? row.dangerZoneIsDeleted
        ? `${row.dangerZoneName} (Silinmiş)`
        : row.dangerZoneName
      : '—';

    const values = [
      row.eventId,
      formatDateTimeTr(row.occurredAtUtc),
      cameraLabel,
      getViolationTypeLabel(row.violationType),
      zoneLabel,
      formatModelScore(row.violationType, row.modelScore),
      getViolationStatusLabel(row.status),
      row.reviewedByUserName ?? '—',
      formatDateTimeTr(row.reviewedAtUtc),
      row.reviewNotes ?? '',
    ];
    lines.push(values.map(escapeCsvCell).join(';'));
  }

  // UTF-8 BOM ensures Excel opens Turkish characters (ğ, ü, ş, ı, İ, ö, ç) cleanly
  return '\uFEFF' + lines.join('\r\n');
}

export async function exportViolationsCsv(
  filters: ViolationFilterParams,
  summary: ReportFilterSummary,
  options?: FetchExportOptions
): Promise<number> {
  const rows = await fetchAllFilteredViolations(filters, options);
  const csvContent = buildViolationsCsvContent(rows, summary);
  const blob = new Blob([csvContent], { type: 'text/csv;charset=utf-8;' });
  triggerDownload(blob, `SafeZone_ISG_Raporu_${getFileDateStamp()}.csv`);
  return rows.length;
}

let cachedRegularFontBase64: string | null = null;
let cachedBoldFontBase64: string | null = null;

function arrayBufferToBase64(buffer: ArrayBuffer): string {
  const bytes = new Uint8Array(buffer);
  const chunkSize = 0x8000;
  let binary = '';
  for (let i = 0; i < bytes.length; i += chunkSize) {
    const chunk = bytes.subarray(i, i + chunkSize);
    binary += String.fromCharCode.apply(null, Array.from(chunk));
  }
  return btoa(binary);
}

async function loadTurkishFonts(doc: jsPDF): Promise<void> {
  if (!cachedRegularFontBase64) {
    const res = await fetch('/fonts/DejaVuSans.ttf');
    if (!res.ok) {
      throw new Error('Türkçe PDF yazı tipi (/fonts/DejaVuSans.ttf) yüklenemedi.');
    }
    cachedRegularFontBase64 = arrayBufferToBase64(await res.arrayBuffer());
  }

  doc.addFileToVFS('DejaVuSans.ttf', cachedRegularFontBase64);
  doc.addFont('DejaVuSans.ttf', 'DejaVuSans', 'normal');

  if (!cachedBoldFontBase64) {
    try {
      const resBold = await fetch('/fonts/DejaVuSans-Bold.ttf');
      if (resBold.ok) {
        cachedBoldFontBase64 = arrayBufferToBase64(await resBold.arrayBuffer());
      }
    } catch {
      // Optional bold font fallback
    }
  }

  if (cachedBoldFontBase64) {
    doc.addFileToVFS('DejaVuSans-Bold.ttf', cachedBoldFontBase64);
    doc.addFont('DejaVuSans-Bold.ttf', 'DejaVuSans', 'bold');
  }

  doc.setFont('DejaVuSans', 'normal');
}

export async function exportViolationsPdf(
  filters: ViolationFilterParams,
  summary: ReportFilterSummary,
  options?: FetchExportOptions
): Promise<number> {
  const rows = await fetchAllFilteredViolations(filters, options);

  const doc = new jsPDF({
    orientation: 'landscape',
    unit: 'mm',
    format: 'a4',
  });

  await loadTurkishFonts(doc);

  const pageWidth = doc.internal.pageSize.getWidth();

  // Header Banner
  doc.setFillColor(15, 23, 42); // #0f172a
  doc.rect(0, 0, pageWidth, 24, 'F');

  doc.setTextColor(255, 255, 255);
  doc.setFont('DejaVuSans', cachedBoldFontBase64 ? 'bold' : 'normal');
  doc.setFontSize(15);
  doc.text('SafeZone Vision — İSG İhlal Raporu', 14, 11);

  doc.setFont('DejaVuSans', 'normal');
  doc.setFontSize(9);
  doc.setTextColor(203, 213, 225);
  doc.text(
    `Oluşturma Zamanı: ${formatDateTimeTr(new Date().toISOString())}`,
    14,
    18
  );

  // Filter Metadata Box
  doc.setTextColor(15, 23, 42);
  doc.setFontSize(9);
  const dateRangeText = `Tarih Aralığı: ${summary.fromDate || 'Başlangıç Yok'} – ${summary.toDate || 'Bitiş Yok'}`;
  const filterText = `Tesis: ${summary.siteName || 'Tümü'}  |  Kamera: ${summary.cameraName || 'Tümü'}  |  Tür: ${
    summary.violationType ? getViolationTypeLabel(summary.violationType) : 'Tümü'
  }  |  Durum: ${summary.status ? getViolationStatusLabel(summary.status) : 'Tümü'}`;

  doc.text(dateRangeText, 14, 31);
  doc.text(filterText, 14, 36.5);

  // KPI Summary
  const noHelmetCount = rows.filter((r) => r.violationType === 'NoHelmet').length;
  const noVestCount = rows.filter((r) => r.violationType === 'NoVest').length;
  const dangerZoneCount = rows.filter((r) => r.violationType === 'DangerZoneEntry').length;
  const resolvedCount = rows.filter((r) => r.status === 'Resolved').length;
  const newCount = rows.filter((r) => r.status === 'New').length;

  const kpiLine = `Toplam İhlal: ${rows.length}   •   Baret Eksik: ${noHelmetCount}   •   Yelek Eksik: ${noVestCount}   •   Tehlikeli Bölge Girişi: ${dangerZoneCount}   •   Yeni: ${newCount}   •   Çözüldü: ${resolvedCount}`;

  doc.setFillColor(248, 250, 252);
  doc.setDrawColor(226, 232, 240);
  doc.roundedRect(14, 40, pageWidth - 28, 10, 2, 2, 'FD');
  doc.setFont('DejaVuSans', cachedBoldFontBase64 ? 'bold' : 'normal');
  doc.setFontSize(8.5);
  doc.setTextColor(30, 41, 59);
  doc.text(kpiLine, 18, 46.5);

  // Table
  const tableBody = rows.map((row) => [
    formatDateTimeTr(row.occurredAtUtc),
    row.cameraIsDeleted ? `${row.cameraName} (Silinmiş)` : row.cameraName,
    getViolationTypeLabel(row.violationType),
    row.dangerZoneName
      ? row.dangerZoneIsDeleted
        ? `${row.dangerZoneName} (Silinmiş)`
        : row.dangerZoneName
      : '—',
    formatModelScore(row.violationType, row.modelScore),
    getViolationStatusLabel(row.status),
    row.reviewedByUserName ?? '—',
    row.reviewNotes ? row.reviewNotes.slice(0, 80) : '—',
  ]);

  autoTable(doc, {
    startY: 54,
    head: [
      [
        'Tarih / Saat',
        'Kamera',
        'İhlal Türü',
        'Tehlikeli Bölge',
        'Skor',
        'Durum',
        'İnceleyen',
        'Notlar',
      ],
    ],
    body:
      tableBody.length > 0
        ? tableBody
        : [['Seçili filtrelere uygun ihlal kaydı bulunamadı.', '', '', '', '', '', '', '']],
    styles: {
      font: 'DejaVuSans',
      fontSize: 8,
      cellPadding: 2.5,
      textColor: [15, 23, 42],
    },
    headStyles: {
      font: 'DejaVuSans',
      fontStyle: cachedBoldFontBase64 ? 'bold' : 'normal',
      fillColor: [15, 23, 42],
      textColor: [255, 255, 255],
      fontSize: 8.5,
    },
    alternateRowStyles: {
      fillColor: [248, 250, 252],
    },
    margin: { left: 14, right: 14 },
  });

  doc.save(`SafeZone_ISG_Raporu_${getFileDateStamp()}.pdf`);
  return rows.length;
}
