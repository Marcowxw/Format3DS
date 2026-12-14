// Format3DS - MainForm.cs: ventana principal.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Format3DS
{
    internal sealed class MainForm : Form, IJobHost
    {
        private sealed class ClusterItem
        {
            public readonly int Bytes;
            private readonly string text;
            public ClusterItem(int bytes, string text) { Bytes = bytes; this.text = text; }
            public override string ToString() { return text; }
        }

        private static readonly Color Accent = Color.FromArgb(206, 17, 38);
        private static readonly Color HeaderBack = Color.FromArgb(30, 34, 42);
        private static readonly Color OkColor = Color.FromArgb(22, 120, 60);
        private static readonly Color WarnColor = Color.FromArgb(176, 92, 0);
        private static readonly Color ErrColor = Color.FromArgb(190, 20, 20);

        private readonly ComboBox cmbDisk = new ComboBox();
        private readonly Button btnRefresh = new Button();
        private readonly CheckBox chkShowAll = new CheckBox();
        private readonly Label lblDiskInfo = new Label();
        private readonly ComboBox cmbCluster = new ComboBox();
        private readonly TextBox txtLabel = new TextBox();
        private readonly RadioButton rbRepartition = new RadioButton();
        private readonly RadioButton rbKeep = new RadioButton();
        private readonly CheckBox chkCapacity = new CheckBox();
        private readonly CheckBox chkFullErase = new CheckBox();
        private readonly Label lblPreview = new Label();
        private readonly ProgressBar progress = new ProgressBar();
        private readonly Label lblStatus = new Label();
        private readonly TextBox txtLog = new TextBox();
        private readonly Button btnStart = new Button();
        private readonly Button btnCancel = new Button();
        private readonly Button btnSaveLog = new Button();
        private readonly Button btnClose = new Button();
        private readonly ToolTip tips = new ToolTip();
        private readonly System.Windows.Forms.Timer refreshTimer = new System.Windows.Forms.Timer();
        private GroupBox grpDevice, grpOptions;

        private List<DiskInfo> allDisks = new List<DiskInfo>();
        private volatile bool cancelRequested;
        private bool busy;
        private bool refreshing, refreshPending;
        private string pendingSelection;
        private DateTime lastProgressUi = DateTime.MinValue;

        public MainForm()
        {
            Text = "Format3DS — Formateador FAT32 para microSD de 3DS";
            Font = new Font("Segoe UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(700, 800);
            MinimumSize = new Size(640, 700);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BuildUi();

            refreshTimer.Interval = 1200;
            refreshTimer.Tick += delegate { refreshTimer.Stop(); RefreshDisks(); };
            Shown += delegate
            {
                Log("Format3DS " + Program.Version + " iniciado. Buscando tarjetas…");
                RefreshDisks();
            };
            FormClosing += OnFormClosing;
        }

        // ------------------------------------------------------------------ interfaz

        private void BuildUi()
        {
            SuspendLayout();
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 6;
            root.Padding = new Padding(0, 0, 0, 8);
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            // Cabecera
            Panel header = new Panel();
            header.Dock = DockStyle.Fill;
            header.Margin = new Padding(0);
            header.Paint += PaintHeader;
            header.Resize += delegate { header.Invalidate(); };
            root.Controls.Add(header, 0, 0);

            // ---- Dispositivo
            grpDevice = NewGroup("Dispositivo");
            TableLayoutPanel dev = NewGrid(2);
            dev.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            dev.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            cmbDisk.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbDisk.Dock = DockStyle.Fill;
            cmbDisk.Margin = new Padding(3, 4, 3, 3);
            cmbDisk.SelectedIndexChanged += delegate { UpdateDiskInfo(); };
            btnRefresh.Text = "Actualizar";
            btnRefresh.AutoSize = true;
            btnRefresh.Click += delegate { RefreshDisks(); };
            dev.Controls.Add(cmbDisk, 0, 0);
            dev.Controls.Add(btnRefresh, 1, 0);
            lblDiskInfo.AutoSize = true;
            lblDiskInfo.Margin = new Padding(3, 6, 3, 3);
            lblDiskInfo.MaximumSize = new Size(640, 0);
            dev.Controls.Add(lblDiskInfo, 0, 1);
            dev.SetColumnSpan(lblDiskInfo, 2);
            chkShowAll.Text = "Mostrar también discos fijos y discos duros externos (avanzado: ¡cuidado!)";
            chkShowAll.AutoSize = true;
            chkShowAll.CheckedChanged += delegate { FillDiskCombo(); };
            dev.Controls.Add(chkShowAll, 0, 2);
            dev.SetColumnSpan(chkShowAll, 2);
            grpDevice.Controls.Add(dev);
            root.Controls.Add(grpDevice, 0, 1);

            // ---- Opciones
            grpOptions = NewGroup("Opciones de formato");
            TableLayoutPanel opt = NewGrid(2);
            opt.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            opt.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            cmbCluster.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbCluster.Width = 260;
            cmbCluster.Items.Add(new ClusterItem(32768, "32 KB  (recomendado para 3DS)"));
            cmbCluster.Items.Add(new ClusterItem(16384, "16 KB"));
            cmbCluster.Items.Add(new ClusterItem(8192, "8 KB"));
            cmbCluster.Items.Add(new ClusterItem(4096, "4 KB"));
            cmbCluster.Items.Add(new ClusterItem(65536, "64 KB  (no recomendado)"));
            cmbCluster.SelectedIndex = 0;
            cmbCluster.SelectedIndexChanged += delegate { UpdatePreview(); };
            opt.Controls.Add(NewLabel("Tamaño de clúster:"), 0, 0);
            opt.Controls.Add(cmbCluster, 1, 0);

            txtLabel.Width = 160;
            txtLabel.MaxLength = 11;
            txtLabel.CharacterCasing = CharacterCasing.Upper;
            txtLabel.Text = "3DS";
            txtLabel.TextChanged += delegate { UpdatePreview(); };
            opt.Controls.Add(NewLabel("Etiqueta de volumen:"), 0, 1);
            opt.Controls.Add(txtLabel, 1, 1);

            rbRepartition.Text = "Reparticionar toda la tarjeta: MBR nuevo + 1 partición FAT32 alineada (recomendado)";
            rbRepartition.AutoSize = true;
            rbRepartition.Checked = true;
            rbRepartition.Margin = new Padding(3, 8, 3, 0);
            rbRepartition.CheckedChanged += delegate { UpdateOptionStates(); UpdatePreview(); };
            rbKeep.Text = "Formatear sólo la primera partición existente (como GUIFormat)";
            rbKeep.AutoSize = true;
            rbKeep.CheckedChanged += delegate { UpdateOptionStates(); UpdatePreview(); };
            opt.Controls.Add(rbRepartition, 0, 2); opt.SetColumnSpan(rbRepartition, 2);
            opt.Controls.Add(rbKeep, 0, 3); opt.SetColumnSpan(rbKeep, 2);

            chkCapacity.Text = "Prueba rápida de capacidad real antes de formatear (detecta microSD falsas)";
            chkCapacity.AutoSize = true;
            chkCapacity.Checked = true;
            chkCapacity.Margin = new Padding(3, 8, 3, 0);
            chkFullErase.Text = "Borrado completo: escribir ceros en toda la superficie (lento)";
            chkFullErase.AutoSize = true;
            opt.Controls.Add(chkCapacity, 0, 4); opt.SetColumnSpan(chkCapacity, 2);
            opt.Controls.Add(chkFullErase, 0, 5); opt.SetColumnSpan(chkFullErase, 2);

            lblPreview.AutoSize = true;
            lblPreview.MaximumSize = new Size(640, 0);
            lblPreview.Margin = new Padding(3, 10, 3, 3);
            opt.Controls.Add(lblPreview, 0, 6); opt.SetColumnSpan(lblPreview, 2);
            grpOptions.Controls.Add(opt);
            root.Controls.Add(grpOptions, 0, 2);

            // ---- Progreso
            TableLayoutPanel prog = NewGrid(1);
            prog.Margin = new Padding(10, 6, 10, 0);
            progress.Dock = DockStyle.Fill;
            progress.Height = 22;
            progress.Maximum = 1000;
            lblStatus.AutoSize = true;
            lblStatus.Text = "Listo.";
            lblStatus.Margin = new Padding(0, 4, 0, 0);
            prog.Controls.Add(progress, 0, 0);
            prog.Controls.Add(lblStatus, 0, 1);
            root.Controls.Add(prog, 0, 3);

            // ---- Registro
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Vertical;
            txtLog.Font = new Font("Consolas", 9F);
            txtLog.BackColor = Color.FromArgb(250, 250, 250);
            txtLog.Dock = DockStyle.Fill;
            txtLog.Margin = new Padding(10, 6, 10, 6);
            root.Controls.Add(txtLog, 0, 4);

            // ---- Botones
            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Dock = DockStyle.Fill;
            buttons.AutoSize = true;
            buttons.Margin = new Padding(6, 0, 6, 0);
            SetupButton(btnClose, "Cerrar", delegate { Close(); });
            SetupButton(btnCancel, "Cancelar", OnCancel);
            SetupButton(btnStart, "Formatear", OnStart);
            SetupButton(btnSaveLog, "Guardar registro…", OnSaveLog);
            btnStart.Font = new Font(Font, FontStyle.Bold);
            btnStart.BackColor = Accent;
            btnStart.ForeColor = Color.White;
            btnStart.FlatStyle = FlatStyle.Flat;
            btnStart.FlatAppearance.BorderColor = Color.FromArgb(150, 10, 25);
            btnStart.EnabledChanged += delegate
            {
                // FlatStyle no atenúa el color de fondo: se hace a mano para que se vea deshabilitado.
                btnStart.BackColor = btnStart.Enabled ? Accent : Color.FromArgb(214, 214, 214);
                btnStart.FlatAppearance.BorderColor = btnStart.Enabled ? Color.FromArgb(150, 10, 25) : Color.FromArgb(190, 190, 190);
            };
            btnCancel.Enabled = false;
            buttons.Controls.Add(btnClose);
            buttons.Controls.Add(btnCancel);
            buttons.Controls.Add(btnStart);
            Panel spacer = new Panel();
            spacer.Width = 1; spacer.Height = 1;
            buttons.Controls.Add(spacer);
            buttons.Controls.Add(btnSaveLog);
            buttons.SetFlowBreak(btnStart, false);
            root.Controls.Add(buttons, 0, 5);
            AcceptButton = null;
            CancelButton = btnClose;

            tips.AutoPopDelay = 20000;
            tips.SetToolTip(cmbDisk, "Tarjeta (disco físico) que se va a formatear. Sólo se listan unidades extraíbles.");
            tips.SetToolTip(cmbCluster, "La guía de la 3DS recomienda 32 KB. Si la tarjeta es pequeña se reduce automáticamente.");
            tips.SetToolTip(txtLabel, "Nombre visible del volumen (máximo 11 caracteres, sin acentos).");
            tips.SetToolTip(rbRepartition, "Borra la tabla de particiones (MBR/GPT), crea un MBR nuevo con una sola partición FAT32\r\n" +
                "que empieza a 4 MiB y alinea el área de datos con los bloques de borrado de la flash,\r\n" +
                "como el SD Formatter oficial. Soluciona tarjetas exFAT, GPT o con varias particiones.");
            tips.SetToolTip(rbKeep, "Mantiene la tabla de particiones y formatea la primera partición en FAT32\r\n" +
                "(cambia su tipo a 0x0C). Requiere que la tarjeta ya tenga MBR.");
            tips.SetToolTip(chkCapacity, "Escribe y verifica ~1000 bloques repartidos por toda la tarjeta (unos segundos).\r\n" +
                "Detecta la mayoría de microSD falsificadas. Para una verificación exhaustiva usa H2testw.");
            tips.SetToolTip(chkFullErase, "Sobrescribe toda la tarjeta con ceros antes de formatear. Puede tardar horas.\r\n" +
                "Si lo cancelas, la tarjeta se termina de formatear en modo rápido.");
            tips.SetToolTip(btnCancel, "Omite las fases largas (prueba de capacidad / borrado completo).\r\n" +
                "El formato rápido final siempre se completa para no dejar la tarjeta inutilizable.");

            ResumeLayout(true);
        }

        private static GroupBox NewGroup(string text)
        {
            GroupBox g = new GroupBox();
            g.Text = text;
            g.Dock = DockStyle.Fill;
            g.AutoSize = true;
            g.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            g.Margin = new Padding(10, 8, 10, 0);
            g.Padding = new Padding(8, 4, 8, 6);
            return g;
        }

        private static TableLayoutPanel NewGrid(int columns)
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.ColumnCount = columns;
            t.Dock = DockStyle.Fill;
            t.AutoSize = true;
            t.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            return t;
        }

        private static Label NewLabel(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Anchor = AnchorStyles.Left;
            l.Margin = new Padding(3, 6, 8, 3);
            return l;
        }

        private static void SetupButton(Button b, string text, EventHandler click)
        {
            b.Text = text;
            b.AutoSize = true;
            b.MinimumSize = new Size(100, 30);
            b.Padding = new Padding(8, 0, 8, 0);
            b.Click += click;
        }

        private void PaintHeader(object sender, PaintEventArgs e)
        {
            Panel p = (Panel)sender;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (LinearGradientBrush bg = new LinearGradientBrush(p.ClientRectangle, HeaderBack,
                Color.FromArgb(52, 58, 70), LinearGradientMode.Horizontal))
                g.FillRectangle(bg, p.ClientRectangle);
            using (SolidBrush a = new SolidBrush(Accent))
                g.FillRectangle(a, 0, p.Height - 4, p.Width, 4);

            // Icono de microSD dibujado.
            float s = p.Height / 70f;
            float x = 18 * s, y = 12 * s, w = 34 * s, h = 44 * s, cut = 10 * s;
            using (GraphicsPath card = new GraphicsPath())
            {
                card.AddLines(new[]
                {
                    new PointF(x, y), new PointF(x + w - cut, y), new PointF(x + w, y + cut),
                    new PointF(x + w, y + h), new PointF(x, y + h)
                });
                card.CloseFigure();
                using (SolidBrush b = new SolidBrush(Color.FromArgb(235, 238, 242))) g.FillPath(b, card);
            }
            using (SolidBrush b = new SolidBrush(Accent))
                g.FillRectangle(b, x + 5 * s, y + h - 16 * s, w - 10 * s, 10 * s);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(120, 128, 140)))
                for (int i = 0; i < 4; i++) g.FillRectangle(b, x + (5 + i * 6) * s, y + 4 * s, 3.5f * s, 9 * s);

            using (Font f1 = new Font("Segoe UI Semibold", 15F))
            using (Font f2 = new Font("Segoe UI", 9F))
            {
                g.DrawString("Format3DS", f1, Brushes.White, 64 * s, 9 * s);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(200, 205, 212)))
                {
                    g.DrawString("Formatea microSD en FAT32 para Nintendo 3DS · MBR · clúster 32 KB · datos alineados",
                        f2, b, 66 * s, 40 * s);
                    string v = "v" + Program.Version;
                    SizeF vs = g.MeasureString(v, f2);
                    g.DrawString(v, f2, b, p.Width - vs.Width - 12 * s, 12 * s);
                }
            }
        }

        // ------------------------------------------------------------------ discos

        protected override void WndProc(ref Message m)
        {
            const int WM_DEVICECHANGE = 0x0219;
            base.WndProc(ref m);
            if (m.Msg == WM_DEVICECHANGE && !busy)
            {
                refreshTimer.Stop();
                refreshTimer.Start();
            }
        }

        private void RefreshDisks()
        {
            if (busy) return;
            if (refreshing) { refreshPending = true; return; }
            refreshing = true;
            btnRefresh.Enabled = false;
            DiskInfo sel = cmbDisk.SelectedItem as DiskInfo;
            if (sel != null) pendingSelection = sel.Fingerprint;
            lblStatus.Text = "Buscando dispositivos…";

            Thread t = new Thread(delegate()
            {
                List<DiskInfo> disks = null;
                Exception error = null;
                try { disks = DiskEnumerator.EnumerateDisks(); }
                catch (Exception ex) { error = ex; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        refreshing = false;
                        btnRefresh.Enabled = !busy;
                        if (error != null) Log("Error al enumerar discos: " + error.Message);
                        else allDisks = disks;
                        if (!busy) lblStatus.Text = "Listo.";
                        FillDiskCombo();
                        if (refreshPending) { refreshPending = false; RefreshDisks(); }
                    });
                }
                catch (InvalidOperationException) { /* ventana cerrada */ }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void FillDiskCombo()
        {
            string keep = pendingSelection;
            DiskInfo current = cmbDisk.SelectedItem as DiskInfo;
            if (keep == null && current != null) keep = current.Fingerprint;
            pendingSelection = null;

            cmbDisk.BeginUpdate();
            cmbDisk.Items.Clear();
            foreach (DiskInfo d in allDisks)
            {
                if (d.IsSystemDisk) continue;
                if (!chkShowAll.Checked && !d.LooksRemovable) continue;
                cmbDisk.Items.Add(d);
            }
            int index = -1;
            for (int i = 0; i < cmbDisk.Items.Count; i++)
                if (((DiskInfo)cmbDisk.Items[i]).Fingerprint == keep) index = i;
            // Sólo se preselecciona si no hay duda: una única unidad y además extraíble.
            if (index < 0 && cmbDisk.Items.Count == 1 && ((DiskInfo)cmbDisk.Items[0]).LooksRemovable) index = 0;
            cmbDisk.SelectedIndex = index;
            cmbDisk.EndUpdate();
            UpdateDiskInfo();
        }

        private void UpdateDiskInfo()
        {
            DiskInfo d = cmbDisk.SelectedItem as DiskInfo;
            if (d == null)
            {
                lblDiskInfo.ForeColor = WarnColor;
                lblDiskInfo.Text = cmbDisk.Items.Count > 0
                    ? "Elige la microSD en la lista. Comprueba bien el modelo, el tamaño y la letra de unidad."
                    : "No se encontró ninguna tarjeta. Inserta la microSD en el lector y pulsa \"Actualizar\".";
            }
            else
            {
                lblDiskInfo.ForeColor = SystemColors.ControlText;
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("Modelo: " + d.Model + "    Bus: " + d.BusName + "    Extraíble: " + (d.LooksRemovable ? "sí" : "NO"));
                sb.AppendLine("Capacidad: " + Units.Decimal(d.Size) + " (" + Units.Binary(d.Size) + ") · " +
                              Units.Count(d.Size / d.BytesPerSector) + " sectores de " + d.BytesPerSector + " B");
                string style = d.Style == PartitionStyle.Mbr ? "MBR" : d.Style == PartitionStyle.Gpt ? "GPT" :
                               d.Style == PartitionStyle.Raw ? "ninguna (RAW)" : "desconocida";
                sb.Append("Tabla de particiones: " + style);
                foreach (PartitionInfo p in d.Partitions)
                {
                    sb.AppendLine();
                    sb.Append("   • Partición " + p.Number + ": " + DiskEnumerator.DescribePartitionType(p, d.Style) +
                              ", " + Units.Binary(p.Length) + " desde " + Units.Binary(p.Offset));
                    foreach (VolumeInfo v in d.Volumes)
                        if (v.Offset == p.Offset)
                            sb.Append(" → " + (v.Letters.Length > 0 ? v.Letters + " " : "") + v.FileSystem +
                                      (v.Label.Length > 0 ? " \"" + v.Label + "\"" : ""));
                }
                lblDiskInfo.Text = sb.ToString();
            }
            UpdateOptionStates();
            UpdatePreview();
        }

        // ------------------------------------------------------------------ opciones y vista previa

        private void UpdateOptionStates()
        {
            if (busy) return;
            chkCapacity.Enabled = rbRepartition.Checked;
            if (!rbRepartition.Checked) chkCapacity.Checked = false;
        }

        private FormatOptions CurrentOptions(out string error)
        {
            FormatOptions o = new FormatOptions();
            o.Repartition = rbRepartition.Checked;
            o.ClusterBytes = ((ClusterItem)cmbCluster.SelectedItem).Bytes;
            o.Label = Fat32Structures.NormalizeLabel(txtLabel.Text, out error);
            o.CapacityTest = chkCapacity.Checked && o.Repartition;
            o.FullErase = chkFullErase.Checked;
            return o;
        }

        /// <summary>Calcula el resultado sin tocar la tarjeta y lo muestra; devuelve false si no se puede formatear.</summary>
        private bool UpdatePreview()
        {
            DiskInfo d = cmbDisk.SelectedItem as DiskInfo;
            string error;
            FormatOptions o = CurrentOptions(out error);
            bool ok = false;
            List<string> warnings = new List<string>();
            try
            {
                if (d == null) throw new InvalidOperationException("Selecciona una tarjeta.");
                if (error != null) throw new InvalidOperationException(error);
                if (d.HostsThisProgram)
                    throw new InvalidOperationException("Format3DS se está ejecutando desde esta tarjeta. Cópialo al " +
                                                        "escritorio y ejecútalo desde allí.");
                if (d.BytesPerSector != 512)
                    throw new InvalidOperationException("El lector usa sectores de " + d.BytesPerSector +
                                                        " bytes; la 3DS necesita 512. Usa otro lector.");
                if (d.Size > FormatEngine.MaxMbrBytes)
                    throw new InvalidOperationException("La tarjeta supera 2 TiB; FAT32/MBR no puede usarla entera.");

                Fat32Layout L;
                string note;
                int ss = d.BytesPerSector;
                if (o.Repartition)
                {
                    long start = o.AlignBytes / ss;
                    L = Fat32Layout.ComputeBest(ss, start, Math.Min(d.Size / ss - start, uint.MaxValue),
                        o.ClusterBytes, o.AlignBytes, out note);
                }
                else
                {
                    if (d.Style != PartitionStyle.Mbr)
                        throw new InvalidOperationException("Para conservar la partición, la tarjeta debe usar MBR " +
                                                            "(la 3DS no lee GPT). Elige \"Reparticionar\".");
                    if (d.Partitions.Count == 0)
                        throw new InvalidOperationException("La tarjeta no tiene particiones. Elige \"Reparticionar\".");
                    PartitionInfo p = d.Partitions[0];
                    if (p.Offset == 0)
                        throw new InvalidOperationException("La tarjeta no tiene tabla de particiones. Elige \"Reparticionar\".");
                    L = Fat32Layout.ComputeBest(ss, p.Offset / ss, p.Length / ss, o.ClusterBytes, o.AlignBytes, out note);
                    if (d.Partitions.Count > 1)
                        warnings.Add("La tarjeta tiene " + d.Partitions.Count + " particiones; la 3DS sólo usa la primera.");
                }
                if (note != null) warnings.Add(note);
                if (L.ClusterBytes == 65536) warnings.Add("Los clústeres de 64 KB no son compatibles con todos los dispositivos.");
                if (!d.LooksRemovable) warnings.Add("Este disco NO es extraíble. Asegúrate de que es la tarjeta correcta.");

                StringBuilder sb = new StringBuilder();
                sb.Append("Resultado: " + (o.Repartition ? "MBR + 1 partición " : "partición existente → ") +
                          "FAT32 · clúster " + Units.Cluster(L.ClusterBytes) + " · " + Units.Count(L.ClusterCount) +
                          " clústeres · " + Units.Binary(L.UsableBytes) + " utilizables · datos " +
                          (L.DataAligned ? "alineados a " + (o.AlignBytes / 1048576) + " MiB" : "sin alinear"));
                foreach (string w in warnings) sb.Append("\r\n⚠ " + w);
                lblPreview.Text = sb.ToString();
                lblPreview.ForeColor = warnings.Count > 0 ? WarnColor : OkColor;
                ok = true;
            }
            catch (InvalidOperationException ex)
            {
                lblPreview.Text = "✖ " + ex.Message;
                lblPreview.ForeColor = ErrColor;
            }
            if (!busy) btnStart.Enabled = ok;
            return ok;
        }

        // ------------------------------------------------------------------ formateo

        private void OnStart(object sender, EventArgs e)
        {
            if (busy || !UpdatePreview()) return;
            DiskInfo d = (DiskInfo)cmbDisk.SelectedItem;
            string error;
            FormatOptions o = CurrentOptions(out error);
            if (error != null) { MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            string letters = d.Letters;
            string msg = "Se BORRARÁN DE FORMA PERMANENTE todos los datos de:\r\n\r\n" +
                         "    " + d.Model + " — " + Units.Decimal(d.Size) + " (disco " + d.Number + ", " + d.BusName + ")\r\n" +
                         (letters.Length > 0 ? "    Unidades: " + letters + "\r\n" : "") +
                         "\r\nOperación: " + (o.Repartition ? "reparticionar (MBR) y formatear" : "formatear la primera partición") +
                         " en FAT32, clúster " + Units.Cluster(o.ClusterBytes) +
                         ", etiqueta \"" + (o.Label.Length > 0 ? o.Label : "NO NAME") + "\"." +
                         (o.CapacityTest ? "\r\nIncluye prueba de capacidad real." : "") +
                         (o.FullErase ? "\r\nIncluye borrado completo (puede tardar mucho)." : "") +
                         "\r\n\r\n¿Continuar?";
            if (MessageBox.Show(this, msg, "Confirmar formateo", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (!d.LooksRemovable && MessageBox.Show(this,
                    "El disco " + d.Number + " (" + d.Model + ") NO es un medio extraíble.\r\n\r\n" +
                    "¿Estás COMPLETAMENTE seguro de que quieres borrarlo?", "Confirmación adicional",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            SetBusy(true);
            Log(new string('─', 60));
            Log("Inicio del formateo.");
            Thread worker = new Thread(delegate() { RunJob(d, o); });
            worker.IsBackground = false; // no abortar escrituras a medias si se cierra el proceso
            worker.Start();
        }

        private void RunJob(DiskInfo disk, FormatOptions opt)
        {
            FormatResult result = null;
            Exception error = null;
            DateTime start = DateTime.Now;
            try { result = FormatJob.Execute(disk, opt, this); }
            catch (Exception ex) { error = ex; }
            TimeSpan took = DateTime.Now - start;
            BeginInvoke((MethodInvoker)delegate { OnJobFinished(result, error, took); });
        }

        private void OnJobFinished(FormatResult result, Exception error, TimeSpan took)
        {
            SetBusy(false);
            string elapsed = (took.TotalHours >= 1 ? ((int)took.TotalHours) + " h " : "") + took.Minutes + " min " + took.Seconds + " s";
            if (error == null)
            {
                progress.Value = progress.Maximum;
                lblStatus.Text = "Formateo completado en " + elapsed + ".";
                lblStatus.ForeColor = OkColor;
                TaskbarProgress.Set(Handle, TaskbarProgress.State.Normal, 1);
                Log("FORMATEO COMPLETADO en " + elapsed + ".");
                string where = result.DriveRoot != null ? "Unidad: " + result.DriveRoot + "\r\n" : "";
                MessageBox.Show(this, "¡Listo! La microSD está formateada en FAT32 y lista para la Nintendo 3DS.\r\n\r\n" + where +
                    "Clúster: " + Units.Cluster(result.Layout.ClusterBytes) + "\r\n" +
                    "Espacio utilizable: " + Units.Binary(result.Layout.UsableBytes) + "\r\n" +
                    (result.Capacity != null && result.Capacity.Passed ? "Prueba de capacidad: superada\r\n" : "") +
                    "\r\nYa puedes copiar los archivos a la tarjeta.", "Format3DS", MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                TaskbarProgress.Set(Handle, TaskbarProgress.State.None, 0);
            }
            else
            {
                bool aborted = error is UserAbortException;
                lblStatus.Text = aborted ? "Cancelado." : "Error: el formateo no se completó.";
                lblStatus.ForeColor = aborted ? WarnColor : ErrColor;
                TaskbarProgress.Set(Handle, TaskbarProgress.State.Error, 1);
                bool expected = aborted || error is InvalidOperationException || error is IOException ||
                                error is System.ComponentModel.Win32Exception;
                Log((aborted ? "CANCELADO: " : "ERROR: ") + (expected ? error.Message : error.ToString()));
                MessageBox.Show(this, error.Message + (aborted ? "" :
                    "\r\n\r\nSi la tarjeta quedó inutilizable, vuelve a ejecutar el formateo con \"Reparticionar\"."),
                    "Format3DS", MessageBoxButtons.OK, aborted ? MessageBoxIcon.Warning : MessageBoxIcon.Error);
                TaskbarProgress.Set(Handle, TaskbarProgress.State.None, 0);
            }
            RefreshDisks();
        }

        private void SetBusy(bool value)
        {
            busy = value;
            cancelRequested = false;
            grpDevice.Enabled = !value;
            grpOptions.Enabled = !value;
            btnStart.Enabled = !value;
            btnCancel.Enabled = value;
            btnCancel.Text = "Cancelar";
            btnClose.Enabled = !value;
            lblStatus.ForeColor = SystemColors.ControlText;
            if (value)
            {
                progress.Value = 0;
                progress.Style = ProgressBarStyle.Marquee;
                Cursor = Cursors.AppStarting;
            }
            else
            {
                progress.Style = ProgressBarStyle.Continuous;
                Cursor = Cursors.Default;
                UpdateOptionStates();
                UpdatePreview();
            }
        }

        private void OnCancel(object sender, EventArgs e)
        {
            if (!busy || cancelRequested) return;
            if (MessageBox.Show(this, "¿Omitir las fases largas que quedan (prueba de capacidad / borrado completo)?\r\n\r\n" +
                    "El formato rápido final se completará igualmente para no dejar la tarjeta inutilizable.",
                    "Cancelar", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            cancelRequested = true;
            btnCancel.Enabled = false;
            btnCancel.Text = "Cancelando…";
            Log("Cancelación solicitada por el usuario.");
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!busy) return;
            e.Cancel = true;
            MessageBox.Show(this, "Hay un formateo en curso. Espera a que termine (o pulsa \"Cancelar\" para acortarlo) " +
                "antes de cerrar: interrumpirlo podría dejar la tarjeta inutilizable.", "Format3DS",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void OnSaveLog(object sender, EventArgs e)
        {
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Filter = "Texto (*.txt)|*.txt";
                dlg.FileName = "Format3DS_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try { File.WriteAllText(dlg.FileName, txtLog.Text, Encoding.UTF8); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
        }

        // ------------------------------------------------------------------ IJobHost (llamado desde el hilo de trabajo)

        public void Log(string message)
        {
            string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message.Replace("\r\n", "\r\n           ") + "\r\n";
            if (InvokeRequired) { BeginInvoke((MethodInvoker)delegate { txtLog.AppendText(line); }); return; }
            txtLog.AppendText(line);
        }

        void IJobHost.Progress(string phase, double fraction, string detail)
        {
            DateTime now = DateTime.UtcNow;
            bool important = fraction < 0 || fraction >= 1;
            if (!important && (now - lastProgressUi).TotalMilliseconds < 100) return;
            lastProgressUi = now;
            BeginInvoke((MethodInvoker)delegate
            {
                if (!busy) return;
                lblStatus.Text = phase + (detail != null ? " — " + detail : "") + (fraction >= 0 ? "  (" + (fraction * 100).ToString("0") + " %)" : "…");
                if (fraction < 0)
                {
                    progress.Style = ProgressBarStyle.Marquee;
                    TaskbarProgress.Set(Handle, TaskbarProgress.State.Indeterminate, 0);
                }
                else
                {
                    progress.Style = ProgressBarStyle.Continuous;
                    progress.Value = (int)(Math.Max(0, Math.Min(1, fraction)) * progress.Maximum);
                    TaskbarProgress.Set(Handle, TaskbarProgress.State.Normal, fraction);
                }
            });
        }

        bool IJobHost.CancelRequested { get { return cancelRequested; } }

        bool IJobHost.Ask(string question)
        {
            return (bool)Invoke((Func<bool>)delegate
            {
                TaskbarProgress.Set(Handle, TaskbarProgress.State.Paused, 0.5);
                return MessageBox.Show(this, question, "Format3DS", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            });
        }
    }
}
