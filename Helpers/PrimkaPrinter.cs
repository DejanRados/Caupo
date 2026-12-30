using Caupo.Properties;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using static Caupo.Data.DatabaseTables;

namespace Caupo.Helpers
{
    public static class PrimkaPrinter
    {
        private static bool IsSrbija => Settings.Default.Country == "Srbija";

        private static string OznakaIdentifikacije => Settings.Default.Country switch
        {
            "Srbija" => "PIB",
            "Hrvatska" => "OIB",
            _ => "JIB"
        };

        private static string Valuta => Settings.Default.Country switch
        {
            "Srbija" => "RSD",
            "Hrvatska" => "EUR",
            _ => "KM"
        };

        // ULAZ PIĆA

        public static void Print(IEnumerable<TblUlazStavke> stavke,
            TblFirma klijent, TblUlaz ulaz, TblDobavljaci dobavljac)
        {
            string naslov = IsSrbija ? "PRIJEMNICA ROBE" : "PRIMKA ROBE";

            PrintDocument(
                naslov,
                klijent,
                dobavljac,
                ulaz.BrojUlaza,
                ulaz.Datum,
                ulaz.DatumDokumenta,
                ulaz.BrojFakture,
                ulaz.DatumFakture,
                ulaz.RadnikName,
                stavke.Select(s => (
                    s.Artikl,
                    s.JedinicaMjereName,
                    s.Kolicina,
                    s.CijenaSaUPDV,
                    s.Rabat)));
        }

        // ULAZ REPROMATERIJALA

        public static void Print(IEnumerable<TblUlazRepromaterijalStavka> stavke,
            TblFirma klijent, TblUlazRepromaterijal ulaz, TblDobavljaci dobavljac)
        {
            string naslov = IsSrbija
                ? "PRIJEMNICA REPROMATERIJALA"
                : "PRIMKA REPROMATERIJALA";

            PrintDocument(
                naslov,
                klijent,
                dobavljac,
                ulaz.BrojUlaza,
                ulaz.Datum,
                ulaz.DatumDokumenta,
                ulaz.BrojFakture,
                ulaz.DatumFakture,
                ulaz.RadnikName,
                stavke.Select(s => (
                    s.Artikl,
                    s.JedinicaMjereName,
                    s.Kolicina,
                    s.CijenaSaUPDV ?? throw new InvalidOperationException(
                        $"Nedostaje nabavna cijena za artikl {s.Artikl}."),
                    s.Rabat ?? 0m)));
        }

        // ZAJEDNIČKI DOKUMENT

        private static void PrintDocument(
            string naslov,
            TblFirma klijent,
            TblDobavljaci dobavljac,
            int brojUlaza,
            DateTime datumPrijema,
            DateTime? datumDokumenta,
            string? brojFakture,
            DateTime? datumFakture,
            string? radnik,
            IEnumerable<(string? Artikl, string? JM, decimal Kolicina,
                decimal Cijena, decimal Rabat)> stavke)
        {
            if (!datumDokumenta.HasValue || !datumFakture.HasValue)
                throw new InvalidOperationException(
                    "Unesite datum dokumenta i datum fakture prije štampanja.");

            var doc = new FlowDocument
            {
                PageWidth = 793.7,
                PageHeight = 1122.52,
                PagePadding = new Thickness(30),
                ColumnWidth = double.PositiveInfinity,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 11,
                Foreground = Brushes.Black
            };

            // NASLOV I BROJ DOKUMENTA

            string nazivDokumenta = $"{naslov} {brojUlaza}/{datumDokumenta.Value:yyyy}";

            doc.Blocks.Add(new Paragraph(new Run(nazivDokumenta))
            {
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 0, 0, 20)
            });

            // PODACI FIRME I DOBAVLJAČA

            var podaci = new Table
            {
                CellSpacing = 0,
                Margin = new Thickness(0, 0, 0, 15)
            };

            podaci.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
            podaci.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });

            var podaciGroup = new TableRowGroup();
            var podaciRow = new TableRow();

            podaciRow.Cells.Add(CreatePartnerCell(
                "PRIMALAC",
                klijent.NazivFirme,
                klijent.Adresa,
                klijent.Grad,
                klijent.JIB,
                klijent.PDV));

            podaciRow.Cells.Add(CreatePartnerCell(
                "DOBAVLJAČ",
                dobavljac.Dobavljac,
                dobavljac.Adresa,
                dobavljac.Mjesto,
                dobavljac.JIB,
                dobavljac.PDV));

            podaciGroup.Rows.Add(podaciRow);
            podaci.RowGroups.Add(podaciGroup);
            doc.Blocks.Add(podaci);

            // PODACI O DOKUMENTU

            var dokument = new Paragraph
            {
                Margin = new Thickness(0, 0, 0, 18),
                LineHeight = 19
            };

            AddHeaderLine(dokument, "Datum dokumenta", datumDokumenta.Value.ToString("dd.MM.yyyy."));
            AddHeaderLine(dokument, "Datum prijema robe", datumPrijema.ToString("dd.MM.yyyy."));
            AddHeaderLine(dokument, "Broj fakture", brojFakture);
            AddHeaderLine(dokument, "Datum fakture", datumFakture.Value.ToString("dd.MM.yyyy."));
            AddHeaderLine(dokument, "Valuta", Valuta);

            doc.Blocks.Add(dokument);

            // STAVKE ULAZA

            var tabela = new Table
            {
                CellSpacing = 0,
                Margin = new Thickness(0)
            };

            tabela.Columns.Add(new TableColumn { Width = new GridLength(35) });
            tabela.Columns.Add(new TableColumn { Width = new GridLength(300) });
            tabela.Columns.Add(new TableColumn { Width = new GridLength(45) });
            tabela.Columns.Add(new TableColumn { Width = new GridLength(75) });
            tabela.Columns.Add(new TableColumn { Width = new GridLength(100) });
            tabela.Columns.Add(new TableColumn { Width = new GridLength(65) });
            tabela.Columns.Add(new TableColumn { Width = new GridLength(105) });

            var grupa = new TableRowGroup();
            tabela.RowGroups.Add(grupa);

            var zaglavlje = new TableRow
            {
                Background = new SolidColorBrush(Color.FromRgb(235, 235, 235)),
                FontWeight = FontWeights.Bold
            };

            zaglavlje.Cells.Add(CreateCell("R.br.", TextAlignment.Center));
            zaglavlje.Cells.Add(CreateCell("Naziv artikla", TextAlignment.Left));
            zaglavlje.Cells.Add(CreateCell("JM", TextAlignment.Center));
            zaglavlje.Cells.Add(CreateCell("Količina", TextAlignment.Right));
            zaglavlje.Cells.Add(CreateCell("Cijena sa PDV", TextAlignment.Right));
            zaglavlje.Cells.Add(CreateCell("Rabat %", TextAlignment.Right));
            zaglavlje.Cells.Add(CreateCell("Vrijednost", TextAlignment.Right));

            grupa.Rows.Add(zaglavlje);

            decimal ukupno = 0m;
            int redniBroj = 0;

            foreach (var stavka in stavke)
            {
                decimal vrijednost = stavka.Kolicina * stavka.Cijena *
                    (1m - stavka.Rabat / 100m);

                ukupno += vrijednost;

                var red = new TableRow();

                red.Cells.Add(CreateCell((++redniBroj).ToString(), TextAlignment.Center));
                red.Cells.Add(CreateCell(stavka.Artikl, TextAlignment.Left));
                red.Cells.Add(CreateCell(stavka.JM, TextAlignment.Center));
                red.Cells.Add(CreateCell(stavka.Kolicina.ToString("0.####"), TextAlignment.Right));
                red.Cells.Add(CreateCell(stavka.Cijena.ToString("0.00##"), TextAlignment.Right));
                red.Cells.Add(CreateCell(stavka.Rabat.ToString("0.##"), TextAlignment.Right));
                red.Cells.Add(CreateCell(vrijednost.ToString("N2"), TextAlignment.Right));

                grupa.Rows.Add(red);
            }

            // UKUPNA NABAVNA VRIJEDNOST

            var ukupnoRed = new TableRow
            {
                FontWeight = FontWeights.Bold,
                Background = new SolidColorBrush(Color.FromRgb(235, 235, 235))
            };

            var ukupnoLabel = CreateCell("UKUPNO (" + Valuta + ")", TextAlignment.Right);
            ukupnoLabel.ColumnSpan = 6;

            ukupnoRed.Cells.Add(ukupnoLabel);
            ukupnoRed.Cells.Add(CreateCell(ukupno.ToString("N2"), TextAlignment.Right));

            grupa.Rows.Add(ukupnoRed);
            doc.Blocks.Add(tabela);

            // POTPISI

            var potpisi = new Table
            {
                CellSpacing = 0,
                Margin = new Thickness(0, 35, 0, 0)
            };

            potpisi.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
            potpisi.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });

            var potpisiGroup = new TableRowGroup();
            var potpisiRow = new TableRow();

            potpisiRow.Cells.Add(CreateSignatureCell("Dokument sačinio:", radnik));
            potpisiRow.Cells.Add(CreateSignatureCell("Robu primio:", null));

            potpisiGroup.Rows.Add(potpisiRow);
            potpisi.RowGroups.Add(potpisiGroup);
            doc.Blocks.Add(potpisi);

            // ŠTAMPANJE

            var printDialog = new PrintDialog();

            using var server = new LocalPrintServer();
            var defaultQueue = server.DefaultPrintQueue;

            defaultQueue?.Refresh();

            if (defaultQueue == null || defaultQueue.IsNotAvailable || defaultQueue.IsOffline)
            {
                var pdfPrinter = server.GetPrintQueues()
                    .FirstOrDefault(p => p.FullName.Contains("Microsoft Print to PDF"));

                if (pdfPrinter != null)
                    printDialog.PrintQueue = pdfPrinter;
            }
            else
            {
                printDialog.PrintQueue = defaultQueue;
            }

            printDialog.PrintTicket.PageOrientation = PageOrientation.Portrait;
            printDialog.PrintTicket.PageMediaSize = new PageMediaSize(PageMediaSizeName.ISOA4);

            if (printDialog.ShowDialog() == true)
                printDialog.PrintDocument(
                    ((IDocumentPaginatorSource)doc).DocumentPaginator,
                    nazivDokumenta);
        }

        private static TableCell CreatePartnerCell(
            string naslov, string? naziv, string? adresa,
            string? mjesto, string? identifikacija, string? pdv)
        {
            var paragraph = new Paragraph
            {
                Margin = new Thickness(0),
                LineHeight = 18
            };

            paragraph.Inlines.Add(new Bold(new Run(naslov)));
            paragraph.Inlines.Add(new LineBreak());

            paragraph.Inlines.Add(new Bold(new Run(naziv ?? string.Empty)));
            paragraph.Inlines.Add(new LineBreak());

            if (!string.IsNullOrWhiteSpace(adresa))
            {
                paragraph.Inlines.Add(new Run(adresa));
                paragraph.Inlines.Add(new LineBreak());
            }

            if (!string.IsNullOrWhiteSpace(mjesto))
            {
                paragraph.Inlines.Add(new Run(mjesto));
                paragraph.Inlines.Add(new LineBreak());
            }

            paragraph.Inlines.Add(new Run(
                $"{OznakaIdentifikacije}: {identifikacija}"));

            if (!string.IsNullOrWhiteSpace(pdv))
            {
                paragraph.Inlines.Add(new LineBreak());
                paragraph.Inlines.Add(new Run($"PDV broj: {pdv}"));
            }

            return new TableCell(paragraph)
            {
                Padding = new Thickness(8),
                BorderBrush = Brushes.Black,
                BorderThickness = new Thickness(0.5)
            };
        }

        private static void AddHeaderLine(Paragraph paragraph, string naziv, string? vrijednost)
        {
            if (paragraph.Inlines.Count > 0)
                paragraph.Inlines.Add(new LineBreak());

            paragraph.Inlines.Add(new Bold(new Run(naziv + ": ")));
            paragraph.Inlines.Add(new Run(vrijednost ?? string.Empty));
        }

        private static TableCell CreateCell(string? tekst, TextAlignment alignment)
        {
            return new TableCell(new Paragraph(new Run(tekst ?? string.Empty))
            {
                TextAlignment = alignment,
                Margin = new Thickness(0)
            })
            {
                Padding = new Thickness(5),
                BorderBrush = Brushes.Black,
                BorderThickness = new Thickness(0.5)
            };
        }

        private static TableCell CreateSignatureCell(string naslov, string? ime)
        {
            var paragraph = new Paragraph
            {
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0),
                LineHeight = 20
            };

            paragraph.Inlines.Add(new Run(naslov));
            paragraph.Inlines.Add(new LineBreak());
            paragraph.Inlines.Add(new Run(ime ?? string.Empty));
            paragraph.Inlines.Add(new LineBreak());
            paragraph.Inlines.Add(new LineBreak());
            paragraph.Inlines.Add(new Run("____________________________"));

            return new TableCell(paragraph);
        }
    }
}