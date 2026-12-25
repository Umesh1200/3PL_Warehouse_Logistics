using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Mdm34F02F03AutoAllocateAndSequenceReconciliation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "auto_allocate_requested",
                table: "customer_payments",
                type: "boolean",
                nullable: true);

            migrationBuilder.Sql(@"
                -- F03: Reconcile historical invoice_sequences high-water marks with composite ownership
                -- (client_id, legal_entity_id, country_code, fiscal_year, prefix) without renumbering historical documents.

                -- 1. Promote unambiguous legacy INV sequence rows (single non-null LegalEntityId, zero NULL-LE invoices)
                WITH inv_parsed AS (
                    SELECT
                        i.client_id,
                        i.legal_entity_id,
                        COALESCE(i.seller_country_code, le.country_code) AS country_code,
                        CASE
                            WHEN i.invoice_number ~ '^INV-[0-9]{4}/[0-9]{2}-' THEN CAST(substring(i.invoice_number FROM '^INV-([0-9]{4})/') AS integer)
                            WHEN i.invoice_number ~ '^INV-[0-9]{4}-' THEN CAST(substring(i.invoice_number FROM '^INV-([0-9]{4})-') AS integer)
                            ELSE EXTRACT(YEAR FROM i.invoice_date)::integer
                        END AS fiscal_year,
                        CASE
                            WHEN i.invoice_number ~ '^INV-[0-9]{4}/[0-9]{2}-' THEN substring(i.invoice_number FROM '^INV-([0-9]{4}/[0-9]{2})-')
                            WHEN i.invoice_number ~ '^INV-[0-9]{4}-' THEN substring(i.invoice_number FROM '^INV-([0-9]{4})-')
                            ELSE EXTRACT(YEAR FROM i.invoice_date)::integer::text
                        END AS fiscal_year_label,
                        CASE
                            WHEN i.invoice_number ~ '-[0-9]+$' THEN CAST(substring(i.invoice_number FROM '([0-9]+)$') AS integer)
                            ELSE 0
                        END AS seq_num
                    FROM invoices i
                    LEFT JOIN legal_entities le ON le.legal_entity_id = i.legal_entity_id
                ),
                inv_unambiguous AS (
                    SELECT
                        client_id,
                        fiscal_year,
                        MIN(legal_entity_id::text)::uuid AS sole_le_id,
                        MIN(country_code) AS sole_country_code,
                        MAX(seq_num) AS max_seq
                    FROM inv_parsed
                    WHERE fiscal_year BETWEEN 2000 AND 2100
                    GROUP BY client_id, fiscal_year
                    HAVING COUNT(DISTINCT legal_entity_id) = 1
                       AND BOOL_AND(legal_entity_id IS NOT NULL)
                       AND COUNT(DISTINCT country_code) <= 1
                )
                UPDATE invoice_sequences s
                SET legal_entity_id = u.sole_le_id,
                    country_code = COALESCE(s.country_code, u.sole_country_code),
                    last_sequence_number = GREATEST(s.last_sequence_number, u.max_seq)
                FROM inv_unambiguous u
                WHERE s.client_id = u.client_id
                  AND s.fiscal_year = u.fiscal_year
                  AND s.prefix = 'INV'
                  AND s.legal_entity_id IS NULL
                  AND NOT EXISTS (
                      SELECT 1 FROM invoice_sequences existing
                      WHERE existing.client_id = s.client_id
                        AND existing.legal_entity_id IS NOT DISTINCT FROM u.sole_le_id
                        AND existing.country_code IS NOT DISTINCT FROM COALESCE(s.country_code, u.sole_country_code)
                        AND existing.fiscal_year = s.fiscal_year
                        AND existing.prefix = 'INV'
                  );

                -- 2. Reconcile & seed composite INV sequence rows for every existing (client, le, country, fiscal_year)
                WITH inv_groups AS (
                    SELECT
                        i.client_id,
                        i.legal_entity_id,
                        COALESCE(i.seller_country_code, le.country_code) AS country_code,
                        CASE
                            WHEN i.invoice_number ~ '^INV-[0-9]{4}/[0-9]{2}-' THEN CAST(substring(i.invoice_number FROM '^INV-([0-9]{4})/') AS integer)
                            WHEN i.invoice_number ~ '^INV-[0-9]{4}-' THEN CAST(substring(i.invoice_number FROM '^INV-([0-9]{4})-') AS integer)
                            ELSE EXTRACT(YEAR FROM i.invoice_date)::integer
                        END AS fiscal_year,
                        MAX(
                            CASE
                                WHEN i.invoice_number ~ '^INV-[0-9]{4}/[0-9]{2}-' THEN substring(i.invoice_number FROM '^INV-([0-9]{4}/[0-9]{2})-')
                                WHEN i.invoice_number ~ '^INV-[0-9]{4}-' THEN substring(i.invoice_number FROM '^INV-([0-9]{4})-')
                                ELSE EXTRACT(YEAR FROM i.invoice_date)::integer::text
                            END
                        ) AS fiscal_year_label,
                        MAX(
                            CASE
                                WHEN i.invoice_number ~ '-[0-9]+$' THEN CAST(substring(i.invoice_number FROM '([0-9]+)$') AS integer)
                                ELSE 0
                            END
                        ) AS max_seq
                    FROM invoices i
                    LEFT JOIN legal_entities le ON le.legal_entity_id = i.legal_entity_id
                    GROUP BY
                        i.client_id,
                        i.legal_entity_id,
                        COALESCE(i.seller_country_code, le.country_code),
                        CASE
                            WHEN i.invoice_number ~ '^INV-[0-9]{4}/[0-9]{2}-' THEN CAST(substring(i.invoice_number FROM '^INV-([0-9]{4})/') AS integer)
                            WHEN i.invoice_number ~ '^INV-[0-9]{4}-' THEN CAST(substring(i.invoice_number FROM '^INV-([0-9]{4})-') AS integer)
                            ELSE EXTRACT(YEAR FROM i.invoice_date)::integer
                        END
                )
                UPDATE invoice_sequences s
                SET last_sequence_number = GREATEST(s.last_sequence_number, g.max_seq),
                    fiscal_year_label = COALESCE(s.fiscal_year_label, g.fiscal_year_label)
                FROM inv_groups g
                WHERE g.fiscal_year BETWEEN 2000 AND 2100
                  AND s.client_id = g.client_id
                  AND s.legal_entity_id IS NOT DISTINCT FROM g.legal_entity_id
                  AND s.country_code IS NOT DISTINCT FROM g.country_code
                  AND s.fiscal_year = g.fiscal_year
                  AND s.prefix = 'INV';

                WITH inv_groups AS (
                    SELECT
                        i.client_id,
                        i.legal_entity_id,
                        COALESCE(i.seller_country_code, le.country_code) AS country_code,
                        CASE
                            WHEN i.invoice_number ~ '^INV-[0-9]{4}/[0-9]{2}-' THEN CAST(substring(i.invoice_number FROM '^INV-([0-9]{4})/') AS integer)
                            WHEN i.invoice_number ~ '^INV-[0-9]{4}-' THEN CAST(substring(i.invoice_number FROM '^INV-([0-9]{4})-') AS integer)
                            ELSE EXTRACT(YEAR FROM i.invoice_date)::integer
                        END AS fiscal_year,
                        MAX(
                            CASE
                                WHEN i.invoice_number ~ '^INV-[0-9]{4}/[0-9]{2}-' THEN substring(i.invoice_number FROM '^INV-([0-9]{4}/[0-9]{2})-')
                                WHEN i.invoice_number ~ '^INV-[0-9]{4}-' THEN substring(i.invoice_number FROM '^INV-([0-9]{4})-')
                                ELSE EXTRACT(YEAR FROM i.invoice_date)::integer::text
                            END
                        ) AS fiscal_year_label,
                        MAX(
                            CASE
                                WHEN i.invoice_number ~ '-[0-9]+$' THEN CAST(substring(i.invoice_number FROM '([0-9]+)$') AS integer)
                                ELSE 0
                            END
                        ) AS max_seq
                    FROM invoices i
                    LEFT JOIN legal_entities le ON le.legal_entity_id = i.legal_entity_id
                    GROUP BY
                        i.client_id,
                        i.legal_entity_id,
                        COALESCE(i.seller_country_code, le.country_code),
                        CASE
                            WHEN i.invoice_number ~ '^INV-[0-9]{4}/[0-9]{2}-' THEN CAST(substring(i.invoice_number FROM '^INV-([0-9]{4})/') AS integer)
                            WHEN i.invoice_number ~ '^INV-[0-9]{4}-' THEN CAST(substring(i.invoice_number FROM '^INV-([0-9]{4})-') AS integer)
                            ELSE EXTRACT(YEAR FROM i.invoice_date)::integer
                        END
                )
                INSERT INTO invoice_sequences (
                    sequence_id, client_id, fiscal_year, fiscal_year_label, country_code, legal_entity_id, prefix, last_sequence_number, created_at
                )
                SELECT
                    (md5(g.client_id::text || ':' || COALESCE(g.legal_entity_id::text, 'NONE') || ':' || COALESCE(g.country_code, 'NONE') || ':' || g.fiscal_year::text || ':INV'))::uuid,
                    g.client_id,
                    g.fiscal_year,
                    g.fiscal_year_label,
                    g.country_code,
                    g.legal_entity_id,
                    'INV',
                    GREATEST(
                        g.max_seq,
                        COALESCE((
                            SELECT MAX(l.last_sequence_number)
                            FROM invoice_sequences l
                            WHERE l.client_id = g.client_id
                              AND l.legal_entity_id IS NULL
                              AND l.fiscal_year = g.fiscal_year
                              AND l.prefix = 'INV'
                        ), 0)
                    ),
                    NOW() AT TIME ZONE 'UTC'
                FROM inv_groups g
                WHERE g.fiscal_year BETWEEN 2000 AND 2100
                  AND g.max_seq > 0
                  AND NOT EXISTS (
                      SELECT 1 FROM invoice_sequences existing
                      WHERE existing.client_id = g.client_id
                        AND existing.legal_entity_id IS NOT DISTINCT FROM g.legal_entity_id
                        AND existing.country_code IS NOT DISTINCT FROM g.country_code
                        AND existing.fiscal_year = g.fiscal_year
                        AND existing.prefix = 'INV'
                  );

                -- 3. Reconcile & seed composite CRN sequence rows for credit_notes
                WITH crn_groups AS (
                    SELECT
                        cn.client_id,
                        COALESCE(cn.legal_entity_id, i.legal_entity_id) AS legal_entity_id,
                        COALESCE(le.country_code, i.seller_country_code) AS country_code,
                        CASE
                            WHEN cn.credit_note_number ~ '^CRN-[0-9]{4}/[0-9]{2}-' THEN CAST(substring(cn.credit_note_number FROM '^CRN-([0-9]{4})/') AS integer)
                            WHEN cn.credit_note_number ~ '^CRN-[0-9]{4}-' THEN CAST(substring(cn.credit_note_number FROM '^CRN-([0-9]{4})-') AS integer)
                            ELSE EXTRACT(YEAR FROM cn.issue_date)::integer
                        END AS fiscal_year,
                        MAX(
                            CASE
                                WHEN cn.credit_note_number ~ '^CRN-[0-9]{4}/[0-9]{2}-' THEN substring(cn.credit_note_number FROM '^CRN-([0-9]{4}/[0-9]{2})-')
                                WHEN cn.credit_note_number ~ '^CRN-[0-9]{4}-' THEN substring(cn.credit_note_number FROM '^CRN-([0-9]{4})-')
                                ELSE EXTRACT(YEAR FROM cn.issue_date)::integer::text
                            END
                        ) AS fiscal_year_label,
                        MAX(
                            CASE
                                WHEN cn.credit_note_number ~ '-[0-9]+$' THEN CAST(substring(cn.credit_note_number FROM '([0-9]+)$') AS integer)
                                ELSE 0
                            END
                        ) AS max_seq
                    FROM credit_notes cn
                    LEFT JOIN invoices i ON i.invoice_id = cn.original_invoice_id
                    LEFT JOIN legal_entities le ON le.legal_entity_id = COALESCE(cn.legal_entity_id, i.legal_entity_id)
                    GROUP BY
                        cn.client_id,
                        COALESCE(cn.legal_entity_id, i.legal_entity_id),
                        COALESCE(le.country_code, i.seller_country_code),
                        CASE
                            WHEN cn.credit_note_number ~ '^CRN-[0-9]{4}/[0-9]{2}-' THEN CAST(substring(cn.credit_note_number FROM '^CRN-([0-9]{4})/') AS integer)
                            WHEN cn.credit_note_number ~ '^CRN-[0-9]{4}-' THEN CAST(substring(cn.credit_note_number FROM '^CRN-([0-9]{4})-') AS integer)
                            ELSE EXTRACT(YEAR FROM cn.issue_date)::integer
                        END
                )
                UPDATE invoice_sequences s
                SET last_sequence_number = GREATEST(s.last_sequence_number, g.max_seq),
                    fiscal_year_label = COALESCE(s.fiscal_year_label, g.fiscal_year_label)
                FROM crn_groups g
                WHERE g.fiscal_year BETWEEN 2000 AND 2100
                  AND s.client_id = g.client_id
                  AND s.legal_entity_id IS NOT DISTINCT FROM g.legal_entity_id
                  AND s.country_code IS NOT DISTINCT FROM g.country_code
                  AND s.fiscal_year = g.fiscal_year
                  AND s.prefix = 'CRN';

                WITH crn_groups AS (
                    SELECT
                        cn.client_id,
                        COALESCE(cn.legal_entity_id, i.legal_entity_id) AS legal_entity_id,
                        COALESCE(le.country_code, i.seller_country_code) AS country_code,
                        CASE
                            WHEN cn.credit_note_number ~ '^CRN-[0-9]{4}/[0-9]{2}-' THEN CAST(substring(cn.credit_note_number FROM '^CRN-([0-9]{4})/') AS integer)
                            WHEN cn.credit_note_number ~ '^CRN-[0-9]{4}-' THEN CAST(substring(cn.credit_note_number FROM '^CRN-([0-9]{4})-') AS integer)
                            ELSE EXTRACT(YEAR FROM cn.issue_date)::integer
                        END AS fiscal_year,
                        MAX(
                            CASE
                                WHEN cn.credit_note_number ~ '^CRN-[0-9]{4}/[0-9]{2}-' THEN substring(cn.credit_note_number FROM '^CRN-([0-9]{4}/[0-9]{2})-')
                                WHEN cn.credit_note_number ~ '^CRN-[0-9]{4}-' THEN substring(cn.credit_note_number FROM '^CRN-([0-9]{4})-')
                                ELSE EXTRACT(YEAR FROM cn.issue_date)::integer::text
                            END
                        ) AS fiscal_year_label,
                        MAX(
                            CASE
                                WHEN cn.credit_note_number ~ '-[0-9]+$' THEN CAST(substring(cn.credit_note_number FROM '([0-9]+)$') AS integer)
                                ELSE 0
                            END
                        ) AS max_seq
                    FROM credit_notes cn
                    LEFT JOIN invoices i ON i.invoice_id = cn.original_invoice_id
                    LEFT JOIN legal_entities le ON le.legal_entity_id = COALESCE(cn.legal_entity_id, i.legal_entity_id)
                    GROUP BY
                        cn.client_id,
                        COALESCE(cn.legal_entity_id, i.legal_entity_id),
                        COALESCE(le.country_code, i.seller_country_code),
                        CASE
                            WHEN cn.credit_note_number ~ '^CRN-[0-9]{4}/[0-9]{2}-' THEN CAST(substring(cn.credit_note_number FROM '^CRN-([0-9]{4})/') AS integer)
                            WHEN cn.credit_note_number ~ '^CRN-[0-9]{4}-' THEN CAST(substring(cn.credit_note_number FROM '^CRN-([0-9]{4})-') AS integer)
                            ELSE EXTRACT(YEAR FROM cn.issue_date)::integer
                        END
                )
                INSERT INTO invoice_sequences (
                    sequence_id, client_id, fiscal_year, fiscal_year_label, country_code, legal_entity_id, prefix, last_sequence_number, created_at
                )
                SELECT
                    (md5(g.client_id::text || ':' || COALESCE(g.legal_entity_id::text, 'NONE') || ':' || COALESCE(g.country_code, 'NONE') || ':' || g.fiscal_year::text || ':CRN'))::uuid,
                    g.client_id,
                    g.fiscal_year,
                    g.fiscal_year_label,
                    g.country_code,
                    g.legal_entity_id,
                    'CRN',
                    GREATEST(
                        g.max_seq,
                        COALESCE((
                            SELECT MAX(l.last_sequence_number)
                            FROM invoice_sequences l
                            WHERE l.client_id = g.client_id
                              AND l.legal_entity_id IS NULL
                              AND l.fiscal_year = g.fiscal_year
                              AND l.prefix = 'CRN'
                        ), 0)
                    ),
                    NOW() AT TIME ZONE 'UTC'
                FROM crn_groups g
                WHERE g.fiscal_year BETWEEN 2000 AND 2100
                  AND g.max_seq > 0
                  AND NOT EXISTS (
                      SELECT 1 FROM invoice_sequences existing
                      WHERE existing.client_id = g.client_id
                        AND existing.legal_entity_id IS NOT DISTINCT FROM g.legal_entity_id
                        AND existing.country_code IS NOT DISTINCT FROM g.country_code
                        AND existing.fiscal_year = g.fiscal_year
                        AND existing.prefix = 'CRN'
                  );
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "auto_allocate_requested",
                table: "customer_payments");
        }
    }
}
