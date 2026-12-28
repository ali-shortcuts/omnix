#!/usr/bin/env python3
"""Ingest dedicated collector corpus into OMNIX embedded corpus.
Idempotent by id; preserves source/license/cycle; maps each record to a
bundled skill + governed tool. No padding, no copied Microsoft prose.

Validation (bug-hunt 1807): one corrupt/oversized/schema-drifted line
used to crash the whole ingest (KeyError/json error) or slip through
unchecked (unknown app casing, empty source/license, near-duplicate
prompts differing only by case/punctuation/script variant), and the
target was truncated in place, so a crash mid-write corrupted the
embedded corpus. Now: invalid records are skipped and counted, apps
are canonicalized, prompts dedupe on normalized text, and the write
is atomic (temp file + os.replace). Existing-corpus duplicate ids
fail closed without writing."""
import ipaddress, json, os, pathlib, re, stat, sys, tempfile, unicodedata
from urllib.parse import parse_qsl, unquote, urlparse

root = pathlib.Path(__file__).resolve().parents[1]
target = pathlib.Path(sys.argv[2]).expanduser() if len(sys.argv) > 2 \
    else root / 'knowledge/excel-training-corpus.jsonl'
source = pathlib.Path(sys.argv[1] if len(sys.argv) > 1
    else '~/workspace/omnix-data-collector/corpus/office-training-corpus.jsonl').expanduser()
if len(sys.argv) > 3:
    # Extra args were silently ignored: 'ingest.py src dst
    # --dry-run' still wrote dst.
    print('usage: ingest_collector_corpus.py [source [target]]',
          file=sys.stderr)
    sys.exit(2)

skill = {
 'powerquery_function':'power-query-cleaning','powerquery_category':'power-query-cleaning',
 'dax_function':'pivot-analysis','dax_category':'pivot-analysis',
 'error_value':'error-diagnosis','conditional_formatting':'conditional-formatting',
 'conditional_formatting_rule_type':'conditional-formatting','data_validation_type':'data-validation',
 'data_validation_option':'data-validation','pivot_summarize_by':'pivot-analysis',
 'pivot_show_values_as':'pivot-analysis','chart_type':'chart-storytelling','chart_subtype':'chart-storytelling',
 # Excel JS shapes are dashboard annotations (totals/warnings text
 # boxes), not slides: route to the Excel dashboard skill, which
 # had only 5 records (weakest label), not infographic-slides.
 'excel_shape_js':'dashboard-design','excel_shapecollection_js':'dashboard-design',
 'field_code':'word-document','builtin_style':'styles-formatting','style_type':'styles-formatting',
 'content_control':'form-design-word','section_break':'long-document',
 'animation':'presentation-design','motion_path':'presentation-design','transition':'presentation-design',
 'slide_layout':'presentation-design','autoshape':'infographic-slides',
 'pivot_style':'pivot-analysis',
 'slicer_style':'pivot-analysis',
 'timeline_style':'pivot-analysis',
 'table_style':'table-styles',
 'table_format':'table-styles',
 'cell_style':'styles-formatting',
 'list_number_style':'styles-formatting',
 'theme_color':'styles-formatting',
 'theme_color_scheme':'styles-formatting',
 'theme_font_slot':'styles-formatting',
 'theme_font_token':'styles-formatting',
 'smartart_layout':'infographic-slides',
 'smartart_category':'infographic-slides',
 'slide_layout_constant':'presentation-design',
 'placeholder_type':'presentation-design',
 'chart_type_constant':'chart-storytelling',
 'file_format':'backup-recovery',
 'file_format_constant':'backup-recovery',
 'save_format_constant':'backup-recovery',
 'shape_type':'infographic-slides',
 'connector_type':'infographic-slides',
 'save_as_file_type':'backup-recovery',
 'break_type':'long-document',
 'goto_item':'long-document',
 'borders_index':'styles-formatting',
 'line_style':'styles-formatting',
 'paste_type':'data-cleaning',
 'calculation_mode':'excel-formulas',
 'story_type':'long-document',
 'collapse_direction':'word-document',
 'slideshow_state':'powerpoint-deck',
 'advance_mode':'powerpoint-deck',
 'search_order':'excel-formulas',
 'search_direction':'excel-formulas',
 'header_guess':'data-cleaning',
 'sort_orientation':'data-cleaning',
 'slideshow_pointer':'powerpoint-deck',
 'window_state':'powerpoint-deck',
 'sort_on':'data-cleaning',
 'sort_method':'data-cleaning',
 'direction':'data-cleaning',
 'insert_shift_direction':'data-cleaning',
 'header_footer_index':'headers-footers',
 'find_wrap':'long-document',
 'slide_size_type':'presentation-design',
 'view_type':'powerpoint-deck',
 'transition_speed':'presentation-design',
 'tab_stop_type':'styles-formatting',
 'text_style_type':'styles-formatting',
 'replace_mode':'long-document',
 'delete_shift_direction':'data-cleaning',
 'insert_format_origin':'styles-formatting',
 'anim_accumulate':'presentation-design',
 'anim_additive':'presentation-design',
 'anim_after_effect':'presentation-design',
 'anim_command_type':'presentation-design',
 'anim_direction':'presentation-design',
 'anim_effect':'presentation-design',
 'anim_effect_after':'presentation-design',
 'anim_effect_restart':'presentation-design',
 'anim_filter_subtype':'presentation-design',
 'anim_filter_type':'presentation-design',
 'anim_property':'presentation-design',
 'anim_text_unit_effect':'presentation-design',
 'anim_trigger_type':'presentation-design',
 'anim_type':'presentation-design',
 'animate_by_level':'presentation-design',
 'after_effect':'presentation-design',
 'entry_effect':'presentation-design',
 'text_level_effect':'presentation-design',
 'text_unit_effect':'presentation-design',
 'chart_unit_effect':'presentation-design',
 'sound_effect_type':'presentation-design',
 'mouse_activation':'presentation-design',
 'action_type':'presentation-design',
 'align_command':'infographic-slides',
 'arrange_style':'infographic-slides',
 'zorder_command':'infographic-slides',
 'flip_command':'infographic-slides',
 'arrowhead_style':'styles-formatting',
 'fill_type':'styles-formatting',
 'gradient_style':'styles-formatting',
 'line_dash_style':'styles-formatting',
 'border_type':'styles-formatting',
 'border_weight':'styles-formatting',
 'border_line_style':'styles-formatting',
 'baseline_alignment':'styles-formatting',
 'auto_size':'styles-formatting',
 'bullet_type':'styles-formatting',
 'numbered_bullet_style':'styles-formatting',
 'change_case':'styles-formatting',
 'character_case':'styles-formatting',
 'color_index':'styles-formatting',
 'color_scheme_index':'styles-formatting',
 'follow_colors':'styles-formatting',
 'frame_colors':'styles-formatting',
 'mso_paragraph_alignment':'styles-formatting',
 'ppt_paragraph_alignment':'styles-formatting',
 'paragraph_alignment':'styles-formatting',
 'tab_alignment':'styles-formatting',
 'tab_leader':'styles-formatting',
 'text_direction':'styles-formatting',
 'text_orientation':'styles-formatting',
 'underline_style':'styles-formatting',
 'vertical_anchor':'styles-formatting',
 'far_east_line_break_level':'styles-formatting',
 'indent_control':'styles-formatting',
 'line_spacing_rule':'styles-formatting',
 'row_height_rule':'styles-formatting',
 'page_vertical_alignment':'styles-formatting',
 'cell_vertical_alignment':'styles-formatting',
 'horizontal_alignment':'styles-formatting',
 'vertical_alignment':'styles-formatting',
 'interior_pattern':'styles-formatting',
 'wrap_type':'styles-formatting',
 'datetime_format':'styles-formatting',
 'autofilter_operator':'data-cleaning',
 'paste_special_operation':'data-cleaning',
 'paste_data_type':'data-cleaning',
 'consolidation_function':'pivot-analysis',
 'pivot_field_orientation':'pivot-analysis',
 'cell_type':'excel-formulas',
 'format_condition_operator':'conditional-formatting',
 'sheet_visibility':'workbook-protection',
 'revision_info':'track-changes-review',
 'print_color_type':'print-setup',
 'print_handout_order':'print-setup',
 'print_output_type':'print-setup',
 'print_range_type':'print-setup',
 'slideshow_advance_mode':'powerpoint-deck',
 'alert_level':'powerpoint-deck',
 'html_version':'powerpoint-deck',
 'media_type':'powerpoint-deck',
 'publish_source_type':'powerpoint-deck',
 'selection_type':'powerpoint-deck',
 'sound_format_type':'powerpoint-deck',
 'tri_state':'powerpoint-deck',
 'update_option':'powerpoint-deck',
 'preset_text_effect':'styles-formatting',
 'shadow_type':'styles-formatting',
 'bevel_type':'styles-formatting',
 'reflection_type':'styles-formatting',
 'black_white_mode':'styles-formatting',
 'color_type':'styles-formatting',
 'drop_position':'styles-formatting',
 'callout_type':'infographic-slides',
 'table_style_element':'table-styles',
 'paper_size':'print-setup',
 'page_orientation':'print-setup',
 'page_number_style':'headers-footers',
 'reference_kind':'long-document',
 'reference_type':'long-document',
 'caption_position':'long-document',
 'section_start':'long-document',
 'location_in_table':'pivot-analysis',
 'protection_type':'track-changes-review',
 'sheet_type':'excel-database',
 'wba_template':'excel-database',
 'enable_selection':'workbook-protection',
 'update_links':'backup-recovery',
 'corrupt_load':'backup-recovery',
 'file_access':'backup-recovery',
 'link_type':'backup-recovery',
 'reference_style':'excel-formulas',
 'mouse_pointer':'excel-formulas',
 'text_platform':'excel-formulas',
 'axis_crosses':'chart-storytelling',
 'axis_type':'chart-storytelling',
 'chart_element_type':'chart-storytelling',
 'data_labels_type':'chart-storytelling',
 'display_blanks_as':'chart-storytelling',
 'error_bar_direction':'chart-storytelling',
 'error_bar_include':'chart-storytelling',
 'error_bar_type':'chart-storytelling',
 'legend_position':'chart-storytelling',
 'tick_label_position':'chart-storytelling',
 'tick_mark':'chart-storytelling',
 'trendline_type':'chart-storytelling',
 'format_condition_type':'conditional-formatting',
 'icon_set':'conditional-formatting',
 'sparkline_type':'sparklines',
 'range_auto_format':'table-styles',
 'excel_theme_color':'styles-formatting',
 'excel_underline_style':'styles-formatting',
 # Excel JS API object families (collector cycles 500-511): structured
 # tables feed database builds; range/worksheet/workbook are core Excel
 # data access; filter/sort is data cleaning; named items are named ranges.
 'excel_table_js':'excel-database','excel_tablecollection_js':'excel-database',
 'excel_tablecolumn_js':'excel-database',
 'excel_tablecolumncollection_js':'excel-database',
 'excel_tablerow_js':'excel-database',
 'excel_tablerowcollection_js':'excel-database',
 'excel_range_js':'excel-database','excel_worksheet_js':'excel-database',
 'excel_worksheetcollection_js':'excel-database',
 'excel_workbook_js':'excel-formulas','excel_nameditem_js':'named-ranges',
 'excel_datavalidation_js':'data-validation',
 'excel_datavalidationrule_js':'data-validation',
 'excel_conditionalformat_js':'conditional-formatting',
 'excel_conditionalformatcollection_js':'conditional-formatting',
 'excel_autofilter_js':'data-cleaning','excel_filtercriteria_js':'data-cleaning',
 'excel_sortfield_js':'data-cleaning',
 # Excel JS API families (collector cycles 518-525): protection options
 # strengthen the small workbook-protection label, named-item collections
 # the small named-ranges label, threaded comments are review workflow,
 # range views are core range/database access.
 'excel_worksheetprotection_js':'workbook-protection',
 'excel_worksheetprotectionoptions_js':'workbook-protection',
 'excel_nameditemcollection_js':'named-ranges',
 'excel_rangeview_js':'excel-database',
 'excel_commentcollection_js':'track-changes-review',
 # Excel JS API families (collector cycles 526-533): range formatting is
 # styles, table/range sort is data cleaning (sortfield precedent),
 # workbook protection joins the small workbook-protection label,
 # threaded comment joins commentcollection review workflow.
 'excel_rangeformat_js':'styles-formatting',
 'excel_tablesort_js':'data-cleaning','excel_rangesort_js':'data-cleaning',
 'excel_workbookprotection_js':'workbook-protection',
 'excel_comment_js':'track-changes-review',
 # Excel JS families (collector cycles 552-606): conditional-format
 # sub-objects are conditional formatting; chart sub-objects are chart
 # storytelling; bindings pin database ranges/tables; custom-property
 # collections follow customproperty file-metadata; shape font follows
 # the shape dashboard-annotation precedent.
 'excel_conditionalrangebordercollection_js':'conditional-formatting',
 'excel_databarconditionalformat_js':'conditional-formatting',
 'excel_conditionalrangefont_js':'conditional-formatting',
 'excel_conditionaldatabarnegativeformat_js':'conditional-formatting',
 'excel_conditionaliconcriterion_js':'conditional-formatting',
 'excel_conditionalrangeformat_js':'conditional-formatting',
 'excel_iconsetconditionalformat_js':'conditional-formatting',
 'excel_conditionalcellvaluerule_js':'conditional-formatting',
 'excel_conditionalcolorscalecriteria_js':'conditional-formatting',
 'excel_conditionalcolorscalecriterion_js':'conditional-formatting',
 'excel_conditionaldatabarpositiveformat_js':'conditional-formatting',
 'excel_conditionalformatrule_js':'conditional-formatting',
 'excel_conditionalrangeborder_js':'conditional-formatting',
 'excel_cellvalueconditionalformat_js':'conditional-formatting',
 'excel_colorscaleconditionalformat_js':'conditional-formatting',
 'excel_conditionaldatabarrule_js':'conditional-formatting',
 'excel_conditionalrangefill_js':'conditional-formatting',
 'excel_conditionaltextcomparisonrule_js':'conditional-formatting',
 'excel_conditionaltopbottomrule_js':'conditional-formatting',
 'excel_customconditionalformat_js':'conditional-formatting',
 'excel_presetcriteriaconditionalformat_js':'conditional-formatting',
 'excel_textconditionalformat_js':'conditional-formatting',
 'excel_topbottomconditionalformat_js':'conditional-formatting',
 'excel_conditionalpresetcriteriarule_js':'conditional-formatting',
 'excel_chartaxis_js':'chart-storytelling',
 'excel_charttrendlinelabel_js':'chart-storytelling',
 'excel_charttrendline_js':'chart-storytelling',
 'excel_chartdatalabel_js':'chart-storytelling',
 'excel_chartpoint_js':'chart-storytelling',
 'excel_chartfont_js':'chart-storytelling',
 'excel_chartaxes_js':'chart-storytelling',
 'excel_chartlineformat_js':'chart-storytelling',
 'excel_charttrendlinecollection_js':'chart-storytelling',
 'excel_chartareaformat_js':'chart-storytelling',
 'excel_chartaxisformat_js':'chart-storytelling',
 'excel_chartaxistitle_js':'chart-storytelling',
 'excel_chartborder_js':'chart-storytelling',
 'excel_chartdatalabelformat_js':'chart-storytelling',
 'excel_chartlegendentrycollection_js':'chart-storytelling',
 'excel_chartpointscollection_js':'chart-storytelling',
 'excel_charttitleformat_js':'chart-storytelling',
 'excel_chartfill_js':'chart-storytelling',
 'excel_chartgridlines_js':'chart-storytelling',
 'excel_chartlegendformat_js':'chart-storytelling',
 'excel_chartpointformat_js':'chart-storytelling',
 'excel_chartseriesformat_js':'chart-storytelling',
 'excel_chartaxistitleformat_js':'chart-storytelling',
 'excel_chartformatstring_js':'chart-storytelling',
 'excel_chartgridlinesformat_js':'chart-storytelling',
 'excel_chartlegendentry_js':'chart-storytelling',
 'excel_charttrendlineformat_js':'chart-storytelling',
 'excel_binding_js':'excel-database',
 'excel_bindingcollection_js':'excel-database',
 'excel_custompropertycollection_js':'backup-recovery',
 'excel_shapefont_js':'dashboard-design',
 # Excel JS families (collector cycles 607-640): queries are Power Query,
 # range areas/collections are core range access, shape line/text/group
 # follow the shape dashboard precedent, validation criteria/alert/prompt
 # subtypes are data validation, culture follows application-culture
 # precedent, number/datetime format info is formatting/date handling,
 # iterative calculation is circular-reference handling, range hyperlinks
 # are external links, worksheet custom properties follow customproperty
 # file-metadata precedent, window is view/dashboard state.
 'excel_query_js':'power-query-cleaning',
 'excel_querycollection_js':'power-query-cleaning',
 'excel_rangeareas_js':'excel-database',
 'excel_rangecollection_js':'excel-database',
 'excel_shapelineformat_js':'dashboard-design',
 'excel_textframe_js':'dashboard-design',
 'excel_textrange_js':'dashboard-design',
 'excel_shapegroup_js':'dashboard-design',
 'excel_basicdatavalidation_js':'data-validation',
 'excel_listdatavalidation_js':'data-validation',
 'excel_customdatavalidation_js':'data-validation',
 'excel_datetimedatavalidation_js':'data-validation',
 'excel_datavalidationerroralert_js':'data-validation',
 'excel_datavalidationprompt_js':'data-validation',
 'excel_cultureinfo_js':'excel-formulas',
 'excel_numberformatinfo_js':'styles-formatting',
 'excel_datetimeformatinfo_js':'date-arithmetic',
 'excel_iterativecalculation_js':'circular-reference',
 'excel_rangehyperlink_js':'external-links',
 'excel_worksheetcustomproperty_js':'backup-recovery',
 'excel_worksheetcustompropertycollection_js':'backup-recovery',
 'excel_window_js':'dashboard-design',
 # Excel JS families (collector cycles 641+): comment replies/mentions/
 # rich content and notes are review workflow, page layout/breaks are
 # print setup, header/footer is headers-footers, allow-edit ranges are
 # workbook protection, entity cell values are database data types,
 # formatted-number cell values are number formatting.
 'excel_commentreply_js':'track-changes-review',
 'excel_commentreplycollection_js':'track-changes-review',
 'excel_commentmention_js':'track-changes-review',
 'excel_commentrichcontent_js':'track-changes-review',
 'excel_note_js':'track-changes-review',
 'excel_notecollection_js':'track-changes-review',
 'excel_pagelayout_js':'print-setup',
 'excel_pagebreak_js':'print-setup',
 'excel_pagebreakcollection_js':'print-setup',
 'excel_headerfooter_js':'headers-footers',
 'excel_alloweditrange_js':'workbook-protection',
 'excel_alloweditrangecollection_js':'workbook-protection',
 'excel_entitycellvalue_js':'excel-database',
 'excel_formattednumbercellvalue_js':'styles-formatting',
 # Excel JS families (collector cycles 655-671, trainer 2026-12-26):
 # freeze panes + named sheet views are saved-view/dashboard behaviour,
 # linked workbooks are external links, range-areas collections are
 # multi-range database selections, comment event args/detail are the
 # review workflow (same as comment/reply/mention above). Without these
 # 47 collector records were silently skipped as unknown-kind.
 'excel_worksheetfreezepanes_js':'dashboard-design',
 'excel_linkedworkbook_js':'external-links',
 'excel_linkedworkbookcollection_js':'external-links',
 'excel_namedsheetview_js':'dashboard-design',
 'excel_namedsheetviewcollection_js':'dashboard-design',
 'excel_workbookrangeareas_js':'excel-database',
 'excel_rangeareascollection_js':'excel-database',
 'excel_commentaddedeventargs_js':'track-changes-review',
 'excel_commentchangedeventargs_js':'track-changes-review',
 'excel_commentdeletedeventargs_js':'track-changes-review',
 'excel_commentdetail_js':'track-changes-review',
 # Excel JS API families (collector cycles 534-542): application calc/
 # culture/separators are formula-engine behaviour; document properties
 # and custom properties are file metadata (backup-recovery precedent for
 # file-level records); custom XML parts hold the schema map (database);
 # per-document settings are persistence/cleanup, never secrets.
 'excel_application_js':'excel-formulas',
 'excel_documentproperties_js':'backup-recovery',
 'excel_customproperty_js':'backup-recovery',
 'excel_customxmlpart_js':'excel-database',
 'excel_setting_js':'backup-recovery',
 'excel_settingcollection_js':'backup-recovery',
 'gradient_color_type':'styles-formatting',
 'line_cap_style':'styles-formatting',
 'line_join_style':'styles-formatting',
 'arrowhead_length':'styles-formatting',
 'arrowhead_width':'styles-formatting',
 'preset_gradient':'styles-formatting',
 'preset_material':'styles-formatting',
 'preset_texture':'styles-formatting',
 'text_effect_alignment':'styles-formatting',
 'list_type':'styles-formatting',
 'list_apply_to':'styles-formatting',
 'list_gallery_type':'styles-formatting',
 'field_type':'long-document',
 'revision_type':'track-changes-review',
 'content_control_type':'form-design-word',
 'save_options':'backup-recovery',
 'arabic_numeral':'rtl-document',
 'table_direction':'rtl-document',
 'building_block_type':'word-document',
 'builtin_property':'word-document',
 'statistic':'word-document',
 'word_view_type':'word-document',
 'diagram_type':'infographic-slides',
 'distribute_command':'infographic-slides',
 'editing_type':'infographic-slides',
 'segment_type':'infographic-slides',
 'relative_node_position':'infographic-slides',
 'calculation_state':'excel-formulas','enable_cancel_key':'excel-formulas',
 # Cycles 70-81 kinds: chart labels/series follow chart_type; cube
 # fields follow pivot; table position/autofit/alignment follow
 # table_style; mail-merge family is its own skill; compare/merge
 # follows revision_type; fixed-format/file-dialog/export follows
 # save_format; picture/alignment-tab/preset 3-D follows preset_*;
 # scale_from is PowerPoint msoScaleFrom shape scaling (infographic);
 # print errors follow print_*; filter action is data handling.
 'data_label_position':'chart-storytelling','data_series_type':'chart-storytelling',
 'data_series_date':'chart-storytelling','chart_picture_type':'chart-storytelling',
 'row_col':'chart-storytelling','cube_field_subtype':'pivot-analysis',
 'cube_field_type':'pivot-analysis','table_position':'table-styles',
 'autofit_behavior':'table-styles','row_alignment':'table-styles',
 'preferred_width_type':'table-styles','default_table_behavior':'table-styles',
 'mail_merge_comparison':'mail-merge','mail_merge_main_doc_type':'mail-merge',
 'mail_merge_state':'mail-merge','mail_merge_destination':'mail-merge',
 'mail_merge_mail_format':'mail-merge','picture_color_type':'styles-formatting',
 'alignment_tab_alignment':'styles-formatting','preset_camera':'styles-formatting',
 'preset_three_d_format':'styles-formatting',
 'preset_lighting_direction':'styles-formatting',
 'preset_lighting_softness':'styles-formatting',
 'fixed_format_type':'backup-recovery','fixed_format_quality':'backup-recovery',
 'file_dialog_type':'backup-recovery','file_dialog_view':'backup-recovery',
 'export_format':'backup-recovery','export_optimize_for':'backup-recovery',
 'export_range':'backup-recovery','export_item':'backup-recovery',
 'export_create_bookmarks':'backup-recovery','print_errors':'print-setup',
 'compare_target':'track-changes-review','merge_target':'track-changes-review',
 'merge_format_from':'track-changes-review',
 'show_source_documents':'track-changes-review',
 'compare_granularity':'track-changes-review','scale_from':'infographic-slides',
 'apply_names_order':'named-ranges','filter_action':'data-cleaning',
 'app_language_id':'powerpoint-deck','automation_security':'powerpoint-deck',
 # Cycles 82-87 kinds: outline follows heading structure; Word
 # selection/compatibility/document/proofing kinds are explicit
 # word-document (not host-default luck); table totals follow
 # table_style; text-import split is data handling; outline summary
 # placement follows pivot aggregation; mso orientation follows
 # page_orientation; pivot field/cell types follow pivot; shape
 # export scaling follows export_*.
 'outline_level':'long-document','word_selection_type':'word-document',
 'compatibility_mode':'word-document','document_type':'word-document',
 'new_document_type':'word-document','dictionary_type':'word-document',
 'spelling_error_type':'word-document',
 'proofreading_error_type':'word-document',
 'totals_calculation':'table-styles','window_view':'excel-formulas',
 'text_qualifier':'data-cleaning','text_parsing_type':'data-cleaning',
 'summary_row':'pivot-analysis','summary_column':'pivot-analysis',
 'pivot_field_data_type':'pivot-analysis',
 'pivot_cell_type':'pivot-analysis','mso_orientation':'print-setup',
 'hyperlink_type':'powerpoint-deck','export_mode':'backup-recovery',
 # Remaining single-host kinds, explicit so nothing falls through
 # to a host default by accident. Sort kinds join the sort_on/
 # sort_method data-cleaning family instead of excel-formulas.
 'find_look_at':'excel-formulas','find_look_in':'excel-formulas',
 'movement_type':'word-document','unit_constant':'word-document',
 'number_format':'styles-formatting',
 'number_format_code':'styles-formatting',
 'slideshow_range_type':'powerpoint-deck',
 'slideshow_type':'powerpoint-deck','sort_data_option':'data-cleaning',
 'sort_order':'data-cleaning',
 # Cycles 88+ kinds (392 pending at 7652): prepared routes from
 # 00:07/00:37/01:07 runs plus new kinds routed by precedent.
 # pivot_filter follows pivot_*; warp/text-wrap/frame/number kinds
 # are formatting (preset_text_effect/wrap_type/frame_colors/
 # list_type); ruler_style is table column redistribution;
 # caption kinds are exact captions-crossrefs semantics;
 # media_task_status follows media_type; look_for/generate_table_refs
 # follow find_look_*/reference_style; command_underlines is an
 # access-key (accessibility) setting; guide_orientation follows
 # align_command; doc_inspector_status follows protection_type;
 # open_format follows save_as_file_type; inline_shape_type follows
 # shape_type; marker/display_unit/category are chart constants;
 # orgchart/smartart-node kinds follow smartart_layout.
 # New: shape_style_index preset line/shape style follows preset_*;
 # autofill_type is fill data handling (paste family); error_checks
 # follows error_value; index_format/heading_separator/index_sort_by
 # are Word index structure (long-document, outline precedent);
 # bar_shape/axis_group are chart constants; text_font_align/
 # text_change_case/text_strike/text_caps/font_language_index are
 # text/theme formatting (change_case/theme_font_slot precedents);
 # measurement_units is a Word app setting (dictionary_type);
 # editor_type is protected-range editing (protection_type);
 # footnote/endnote_location are exact footnotes-endnotes semantics.
 # arrange_style already routed (window arrangement, kept).
 'pivot_filter_type':'pivot-analysis',
 'warp_format':'styles-formatting','text_char_wrap':'styles-formatting',
 'wrap_side_type':'styles-formatting','ruler_style':'table-styles',
 'number_type':'styles-formatting','frame_size_rule':'styles-formatting',
 'frameset_size_type':'styles-formatting',
 'caption_label_id':'captions-crossrefs',
 'caption_number_style':'captions-crossrefs',
 'media_task_status':'powerpoint-deck','look_for':'excel-formulas',
 'generate_table_refs':'excel-formulas',
 'command_underlines':'accessibility-check',
 'guide_orientation':'infographic-slides',
 'doc_inspector_status':'track-changes-review',
 'open_format':'backup-recovery','inline_shape_type':'infographic-slides',
 'marker_style':'chart-storytelling','display_unit':'chart-storytelling',
 'category_type':'chart-storytelling',
 'orgchart_layout_type':'infographic-slides',
 'smartart_node_position':'infographic-slides',
 'smartart_node_type':'infographic-slides',
 'shape_style_index':'styles-formatting','autofill_type':'data-cleaning',
 'error_checks':'error-diagnosis','index_format':'long-document',
 'bar_shape':'chart-storytelling','text_font_align':'styles-formatting',
 'measurement_units':'word-document','heading_separator':'long-document',
 'text_change_case':'styles-formatting','editor_type':'track-changes-review',
 'text_strike':'styles-formatting','text_caps':'styles-formatting',
 'font_language_index':'styles-formatting',
 'footnote_location':'footnotes-endnotes',
 'endnote_location':'footnotes-endnotes','index_sort_by':'long-document',
 'axis_group':'chart-storytelling',
 # Collector grew 6193->6375 during this run; snapshot frozen at
 # 6375 and these kinds routed by precedent: mso_datetime_format
 # follows datetime_format; calendar_type/cursor_type are Word app
 # constants (dictionary_type); form_control is exact form-controls
 # semantics; time_periods/condition_value_type/contains_operator
 # are conditional-formatting rules; print_out_*/page_break*/
 # gutter_style* are print/page setup; relative_*_position frame
 # positioning follows frame_colors; legacy command-bar kinds
 # (bar_*/button_*/control_ole_usage/doc_property_type) are explicit
 # powerpoint-deck app constants; sort_field_type/sort_separator
 # join the sort data-cleaning family; style_sort is Styles pane;
 # page_number_alignment follows page_number_style;
 # pivot_table_source_type follows pivot_*; comment_display_mode is
 # review markup; display_drawing_objects follows window_view;
 # save_conflict_resolution follows save_*; copy_picture_format
 # follows paste_type data handling.
 'mso_datetime_format':'styles-formatting','calendar_type':'word-document',
 'form_control':'form-controls','time_periods':'conditional-formatting',
 'print_out_item':'print-setup','print_out_range':'print-setup',
 'condition_value_type':'conditional-formatting',
 'relative_horizontal_position':'styles-formatting',
 'relative_vertical_position':'styles-formatting',
 'bar_protection':'powerpoint-deck','bar_position':'powerpoint-deck',
 'bar_type':'powerpoint-deck','button_style':'powerpoint-deck',
 'button_state':'powerpoint-deck','control_ole_usage':'powerpoint-deck',
 'doc_property_type':'powerpoint-deck','sort_field_type':'data-cleaning',
 'sort_separator':'data-cleaning','style_sort':'styles-formatting',
 'page_number_alignment':'headers-footers',
 'pivot_table_source_type':'pivot-analysis','cursor_type':'word-document',
 'contains_operator':'conditional-formatting','gutter_style':'print-setup',
 'gutter_style_old':'print-setup',
 'comment_display_mode':'track-changes-review',
 'display_drawing_objects':'excel-formulas','page_break':'print-setup',
 'page_break_extent':'print-setup',
 'save_conflict_resolution':'backup-recovery',
 'copy_picture_format':'data-cleaning',
 'worksheet_function':'excel-formulas',
 # Cycles 103-109 kinds (277 pending at 2026-12-23 03:07 Kabul):
 # explicit routes by precedent, never host-default label noise.
 # Fill/preset/shadow/text-effect follow preset_*/shadow_type/
 # interior_pattern (styles-formatting); control follows form
 # controls; pivot/slicer/timeline/sparkline/databar follow their
 # feature skills; browse follows goto_item (long-document);
 # permission/save-access follow workbook-protection; shape
 # placement follows shape_type; XML import/export is data handling.
 'pattern_type':'styles-formatting','texture_type':'styles-formatting',
 'preset_text_effect_shape':'styles-formatting',
 'preset_extrusion_direction':'styles-formatting',
 'shadow_style':'styles-formatting','text_animation':'styles-formatting',
 'omath_justification':'styles-formatting','omath_type':'styles-formatting',
 'border_distance_from':'styles-formatting',
 'control_type':'form-controls','pivot_field_calculation':'pivot-analysis',
 'browse_target':'long-document','permission':'workbook-protection',
 'save_as_access_mode':'workbook-protection',
 'mail_merge_active_record':'mail-merge',
 'general_constant':'word-document','auto_macro':'word-document',
 'browser_level':'word-document','placement':'infographic-slides',
 'chart_split_type':'chart-storytelling',
 'menu_animation':'presentation-design',
 'timeline_level':'slicers-timelines','slicer_sort':'slicers-timelines',
 'slicer_cross_filter_type':'slicers-timelines',
 'slicer_cache_type':'slicers-timelines',
 'search_in':'backup-recovery','print_out_pages':'print-setup',
 'databar_axis_position':'conditional-formatting',
 'databar_fill_type':'conditional-formatting',
 'databar_border_type':'conditional-formatting',
 'databar_negative_color_type':'conditional-formatting',
 'spark_scale':'sparklines','sparkline_row_col':'sparklines',
 'xml_import_result':'data-cleaning','xml_export_result':'data-cleaning',
 'cut_copy_mode':'data-cleaning',
 'file_search_file_type':'backup-recovery',
 'file_search_last_modified':'backup-recovery',
 'file_search_sort_by':'backup-recovery',
 'file_search_sort_order':'backup-recovery',
 'smart_tag_control_type':'form-controls',
 'connection_type':'external-links','command_type':'external-links',
 'query_type':'external-links','robust_connect':'external-links',
 'credentials_method':'external-links','source_type':'external-links',
 'coauthor_lock_type':'track-changes-review',
 'line_ending_type':'backup-recovery',
 'xml_node_type':'data-cleaning','xml_validation_status':'data-cleaning',
 # Cycles 100-127 kinds: explicit routes, no host guess.
 'goto_direction':'long-document','window_type':'excel-formulas',
 'omath_frac_type':'word-document','omath_vert_align_type':'word-document',
 'omath_function_type':'word-document','omath_break_bin':'word-document',
 'omath_break_sub':'word-document','omath_horiz_align':'word-document',
 'omath_spacing_rule':'word-document',
 'special_cells_value':'data-cleaning','list_object_source_type':'data-cleaning',
 'run_auto_macro':'excel-formulas','feature_install':'backup-recovery',
 'balloon_type':'form-controls','button_set_type':'form-controls',
 'icon_type':'infographic-slides','mapped_data_field':'mail-merge',
 'key_category':'form-controls','key_code':'form-controls',
 'link_status':'external-links','link_info':'external-links',
 'link_kind':'external-links','ole_type':'external-links',
 'ole_verb':'external-links',
 'protected_view_close_reason':'workbook-protection',
 'save_action':'backup-recovery','horizontal_anchor':'infographic-slides',
 'remove_doc_info_type':'track-changes-review',
 'parameter_data_type':'external-links','parameter_type':'external-links',
 'web_formatting':'external-links','layout_row_type':'pivot-analysis',
 'range_value_data_type':'data-cleaning','character_set':'styles-formatting',
 'custom_xml_node_type':'data-cleaning',
 'custom_xml_validation_error_type':'data-cleaning',
 'column_data_type':'data-cleaning','calc_for':'excel-formulas',
 'target_browser':'backup-recovery','sync_event_type':'backup-recovery',
 'sync_status_type':'backup-recovery','sync_version_type':'backup-recovery',
 'sync_conflict_resolution':'backup-recovery',
 'sync_error_type':'backup-recovery',
 'compatibility_option':'word-document',
 'horizontal_in_vertical_type':'rtl-document',
 'use_formatting_from':'styles-formatting',
 'check_in_version_type':'backup-recovery','mouse_button':'form-controls',
 'web_selection_type':'data-cleaning',
 'series_name_level':'chart-storytelling',
 'category_label_level':'chart-storytelling','bins_type':'chart-storytelling',
 'file_validation_mode':'workbook-protection',
 'script_language':'excel-formulas','screen_size':'presentation-design',
 'path_format':'infographic-slides',
 # Cycles 128-130 kinds: explicit routes, no host guess.
 # Mail-merge filter/merge/source kinds join the mail_merge_* family;
 # phonetic guide/alignment follows paragraph_alignment formatting;
 # wizard message/action types are PowerPoint wizard constants;
 # document/flow direction follows table_direction (rtl-document);
 # chart_gallery/scale_type are chart constants (chart_type precedent);
 # print order/location follow print_*; original_format/file_find_sort_by
 # follow file_search_*/save_format file handling.
 'list_data_type':'data-cleaning','filter_comparison':'mail-merge',
 'merge_subtype':'mail-merge','mail_merge_data_source':'mail-merge',
 'file_find_sort_by':'backup-recovery',
 'phonetic_guide_alignment':'styles-formatting',
 'quick_analysis_mode':'pivot-analysis','merge_command':'infographic-slides',
 'wizard_msg_type':'powerpoint-deck',
 'phonetic_alignment':'styles-formatting','wizard_act_type':'powerpoint-deck',
 'original_format':'backup-recovery','field_shading':'form-design-word',
 'print_location':'print-setup','chart_gallery':'chart-storytelling',
 'document_direction':'rtl-document','flow_direction':'rtl-document',
 'order':'print-setup','scale_type':'chart-storytelling',
 'filter_conjunction':'mail-merge',
 # Cycles 131-133 kinds (frozen v0.2 ingest to 9543; collector
 # snapshot 7692 records): explicit routes, no host guess.
 # language_id follows app_language_id; revisions family follows
 # revision_type/comment_display_mode; thread_mode is multi-threaded
 # calculation (calculation_mode precedent, not comment threading);
 # import_data_as is query-table import target (query_type family);
 # cell_insertion_mode joins insert/delete shift data handling;
 # smart_tag_display_mode follows smart_tag_control_type;
 # tick_label_orientation follows tick_label_position.
 'cell_insertion_mode':'data-cleaning','import_data_as':'external-links',
 'language_id':'powerpoint-deck','revised_lines_mark':'track-changes-review',
 'revisions_markup':'track-changes-review',
 'revisions_mode':'track-changes-review',
 'revisions_view':'track-changes-review',
 'smart_tag_display_mode':'form-controls','thread_mode':'excel-formulas',
 'tick_label_orientation':'chart-storytelling',
 # Cycles 134-136 kinds (post-v0.2 freeze ingest; collector snapshot
 # 7841 records): explicit routes, no host guess. color/font_bias are
 # Word formatting constants (theme_color/font_language_index
 # precedents); application_international is Excel locale state that
 # changes formula separators/function language (excel-formulas);
 # above_below/dupe_unique are conditional-formatting rule kinds;
 # cv_error follows error_value; alert_* are deprecated Office
 # Assistant constants and backstage_group_style is File-tab chrome
 # (alert_level/app-language mso app-constant precedents, not slide
 # design), so both pin to powerpoint-deck explicitly.
 'color':'styles-formatting','font_bias':'styles-formatting',
 'application_international':'excel-formulas',
 'above_below':'conditional-formatting',
 'dupe_unique':'conditional-formatting','cv_error':'error-diagnosis',
 'alert_button_type':'powerpoint-deck',
 'alert_cancel_type':'powerpoint-deck',
 'alert_icon_type':'powerpoint-deck',
 'alert_default_type':'powerpoint-deck',
 'backstage_group_style':'powerpoint-deck',
 # Cycles 137+ kinds (trainer 2026-12-23 08:37 Kabul): explicit pins.
 # content_control_* follow content_control; chart_item/data_label_*
 # follow chart_element_type/data_label_position; proofing kinds
 # (arabic/french/hebrew speller, spelling_word_type) and
 # information_type (Range.Information position query),
 # bookmark_sort_by, cursor_movement, calendar_type_bi are Word app
 # state with no proofing/navigation label, so word-document;
 # alignment_tab/list_continue/quick-style are styles-formatting;
 # auto_versions follows save_options; column_width follows
 # ruler_style (table column width).
 'content_control_appearance':'form-design-word',
 'content_control_level':'form-design-word',
 'content_control_date_storage':'form-design-word',
 'chart_item':'chart-storytelling',
 'data_label_separator':'chart-storytelling',
 'information_type':'word-document','bookmark_sort_by':'word-document',
 'cursor_movement':'word-document','calendar_type_bi':'word-document',
 'arabic_speller':'word-document','french_speller':'word-document',
 'hebrew_spell_start':'word-document',
 'spelling_word_type':'word-document',
 'alignment_tab_relative':'styles-formatting',
 'list_continue':'styles-formatting',
 'apply_quick_style_sets':'styles-formatting',
 'auto_versions':'backup-recovery','column_width':'table-styles',
 # Trainer 2026-12-23 09:07 Kabul: paste_options/paste_recovery_type
 # follow paste_type; ole_placement follows placement;
 # calculated_member_type is OLAP cube -> pivot-analysis;
 # envelope_orientation/custom_label_page_size are Word
 # envelopes/labels -> mail-merge family.
 'paste_options':'data-cleaning','paste_recovery_type':'data-cleaning',
 'ole_placement':'infographic-slides',
 'calculated_member_type':'pivot-analysis',
 'envelope_orientation':'mail-merge',
 'custom_label_page_size':'mail-merge',
 # Trainer 2026-12-23 09:37 Kabul: builtin_dialog/selection_flags/
 # reading_layout_margin/document_medium are Word app state
 # (document_type/word_view_type/information_type precedents);
 # shared_workspace_task_* is collaboration task state
 # (coauthor_lock_type precedent); text_*_overflow is text-frame
 # overflow formatting (text_orientation/wrap_type); end_style_cap
 # is chart error-bar cap (error_bar precedent); creator_code is an
 # Excel app constant pin (run_auto_macro precedent);
 # pivot_condition_scope explicit (pivot family).
 'builtin_dialog':'word-document','selection_flags':'word-document',
 'reading_layout_margin':'word-document',
 'document_medium':'word-document',
 'shared_workspace_task_status':'track-changes-review',
 'shared_workspace_task_priority':'track-changes-review',
 'text_vertical_overflow':'styles-formatting',
 'text_horizontal_overflow':'styles-formatting',
 'end_style_cap':'chart-storytelling','creator_code':'excel-formulas',
 'pivot_condition_scope':'pivot-analysis',
 # builtin_style_constant is the WdBuiltinStyle constant list
 # (builtin_style precedent, explicit instead of substring fallback);
 # global_constant is Excel's mixed xl* app-constant list
 # (creator_code/run_auto_macro app-constant pin precedent);
 # balloon_button/error_type are deprecated Assistant balloon state
 # (balloon_type precedent).
 'builtin_style_constant':'styles-formatting',
 'global_constant':'excel-formulas',
 'balloon_button_type':'form-controls',
 'balloon_error_type':'form-controls',
 # Trainer 2026-12-23 10:37 Kabul: dialog_tab is the WdWordDialogTab
 # active-tab selector paired with builtin_dialog (word-document);
 # pivot_line/layout_form/allocation_* are PivotTable layout and
 # OLAP allocation constants (pivot_*/layout_row_type precedents);
 # file_validation_pivot_mode follows file_validation_mode;
 # revisions_balloon_margin follows revisions_* family;
 # wrap_type_merged follows wrap_type formatting.
 'dialog_tab':'word-document',
 'pivot_line_type':'pivot-analysis',
 'layout_form_type':'pivot-analysis',
 'allocation_method':'pivot-analysis',
 'allocation_value':'pivot-analysis',
 'file_validation_pivot_mode':'workbook-protection',
 'revisions_balloon_margin':'track-changes-review',
 'wrap_type_merged':'styles-formatting',
 # Trainer 2026-12-23 11:07 Kabul: organizer_object is the Word
 # template Organizer selector and month_names a Word locale setting
 # (builtin_dialog/calendar_type precedents); page_fit is print-
 # preview page fitting (print_out_pages precedent); number_form
 # (lining/oldstyle numerals) and mso_auto_size are text/shape
 # formatting (font_*/auto_size precedents); contact_card_type is an
 # mso app constant with no contacts label (powerpoint-deck pin).
 'organizer_object':'word-document',
 'page_fit':'print-setup',
 'number_form':'styles-formatting',
 'month_names':'word-document',
 'mso_auto_size':'styles-formatting',
 'contact_card_type':'powerpoint-deck',
 # Same run, collector grew mid-ingest: index_type and toa/tof/toc
 # format constants are long-document tables/indexes
 # (index_format/index_sort_by precedents); xl date-period filter
 # follows filter_action (not wd mail-merge filter_comparison);
 # xl list_conflict follows list_data_type/list_object_source_type.
 'index_type':'long-document',
 'toa_format':'long-document',
 'tof_format':'long-document',
 'toc_format':'long-document',
 'filter_all_dates_in_period':'data-cleaning',
 'list_conflict':'data-cleaning',
 # Trainer 2026-12-23 11:37 Kabul: wdLineWidth* is border line width
 # (line_style/line_dash_style precedents); wdLayoutMode* is Word
 # document layout state (reading_layout_margin precedent);
 # xl chart element position / picture placement follow
 # chart_element_type/chart_picture_type; mso HTML project
 # open/state follows html_version (powerpoint-deck pin).
 'line_width':'styles-formatting',
 'layout_mode':'word-document',
 'chart_element_position':'chart-storytelling',
 'chart_picture_placement':'chart-storytelling',
 'mso_html_project_open':'powerpoint-deck',
 'mso_html_project_state':'powerpoint-deck',
 # Trainer 2026-12-23 12:07 Kabul: wdSalutation*/wdGender* are letter
 # salutation fields (mail_merge_* family); xlCalculationInterruptKey
 # follows enable_cancel_key/calculation_mode; msoSyncCompare* follows
 # the sync_* document-sync family (backup-recovery).
 # slideshow_range_type already routed above (powerpoint-deck).
 'salutation_type':'mail-merge',
 'salutation_gender':'mail-merge',
 'calculation_interrupt_key':'excel-formulas',
 'sync_compare_type':'backup-recovery',
 # Trainer 2026-12-23 12:37 Kabul: wdConditionCode* are table-style
 # conditions (wdFirstRow/wdOddRowBanding, table_style family);
 # wdPartOfSpeech*/wdCountry* are Word proofing/locale state
 # (proofreading_error_type/month_names precedents);
 # xlMSApplication* is cross-app interop (ole_*/link_* family);
 # ppShapeFormat* is shape export format (export_format precedent).
 'condition_code':'table-styles',
 'part_of_speech':'word-document',
 'country_setting':'word-document',
 'ms_application':'external-links',
 'shape_export_format':'backup-recovery',
 # Trainer 2026-12-23 14:07 Kabul: xlFillWith* is FillAcrossSheets
 # copy mode (paste_type precedent, NOT the 'fill' style fallback);
 # DynamicFilterCriteria JS is table-column dynamic filtering
 # (filter_action/autofilter_operator precedent); msoBaselineAlign*/
 # msoTabAlign*/wdReadingOrder* are text formatting state
 # (baseline_alignment/tab_alignment/text_direction precedents).
 # language_id is host-split in route() below: Word wdLanguageID*
 # proofing/locale -> word-document, PowerPoint mso* stays deck.
 'fill_with':'data-cleaning',
 'dynamic_filter_criteria_js':'data-cleaning',
 'mso_baseline_alignment':'styles-formatting',
 'text_tab_align':'styles-formatting',
 'reading_order':'styles-formatting',
 # Trainer 2026-12-23 14:37 Kabul: Office Add-ins JS enums follow
 # their VBA precedents — ClearApplyTo is range-clear scope
 # (paste_type/fill_with data-cleaning precedent), Word
 # ContentControlType subtypes -> form-design-word
 # (content_control_type precedent), PowerPoint ShapeType ->
 # infographic-slides (shape_type precedent).
 'clear_apply_to_js':'data-cleaning',
 'content_control_type_js':'form-design-word',
 'shape_type_js':'infographic-slides',
 # Trainer 2026-12-23 15:07 Kabul: BorderLineStyle/Word Alignment
 # follow borders_index/line_style/alignment_tab -> styles-formatting
 # (not table-styles); PowerPoint ShapeFillType follows shape_type.
 'border_line_style_js':'styles-formatting',
 'alignment_js':'styles-formatting',
 'shape_fill_type_js':'infographic-slides',
 # Trainer 2026-12-23 15:37 Kabul: BorderIndex follows
 # border_line_style_js/borders_index -> styles-formatting;
 # Word UnderlineType follows underline precedents in
 # styles-formatting; PowerPoint PlaceholderType follows
 # slide_layout/placeholder precedents -> presentation-design.
 'border_index_js':'styles-formatting',
 'underline_type_js':'styles-formatting',
 'placeholder_type_js':'presentation-design',
 # Trainer 2026-12-23 15:37 Kabul (collector grew mid-run):
 # Excel FilterOn follows filter_action -> data-cleaning;
 # Word BreakType follows break_type -> long-document.
 'filter_on_js':'data-cleaning',
 'break_type_js':'long-document',
 # Trainer 2026-12-23 16:37 Kabul: Excel ConditionalFormatType
 # follows conditional_formatting_rule_type -> conditional-formatting;
 # Word ListType follows list_number_style -> styles-formatting;
 # PowerPoint ShapeLineDashStyle follows shape_type_js/
 # shape_fill_type_js -> infographic-slides.
 'conditional_format_type_js':'conditional-formatting',
 'list_type_js':'styles-formatting',
 'shape_line_dash_style_js':'infographic-slides',
 # Trainer 2026-12-23 16:37 Kabul (collector grew mid-run to 9365):
 # Word TableCellInsertionLocation follows cell_insertion_mode
 # -> data-cleaning; PowerPoint TextVerticalAlignment follows
 # vertical_alignment/cell_vertical_alignment -> styles-formatting.
 'table_cell_insertion_location_js':'data-cleaning',
 'text_vertical_alignment_js':'styles-formatting',
 # Trainer 2026-12-23 19:37 Kabul: JS enums follow VBA precedents —
 # sheet_visibility/calculation_mode/icon_set/header_footer_index/
 # auto_size kinds already routed; Word InsertLocation/BodyType/
 # OperationUnit -> word-document (cursor_type precedent); Excel
 # RangeCopyType -> data-cleaning (paste_type precedent);
 # InsertSlideFormatting -> presentation-design (slide_layout
 # precedent). ShapeFontUnderlineStyle made explicit to
 # styles-formatting (underline_type_js precedent; substring
 # fallback had sent it to presentation-design).
 'sheet_visibility_js':'workbook-protection',
 'calculation_mode_js':'excel-formulas',
 'icon_set_js':'conditional-formatting',
 'header_footer_type_js':'headers-footers',
 'shape_auto_size_js':'styles-formatting',
 'shape_font_underline_style_js':'styles-formatting',
 'insert_location_js':'word-document',
 'body_type_js':'word-document',
 'operation_unit_js':'word-document',
 'range_copy_type_js':'data-cleaning',
 'insert_slide_formatting_js':'presentation-design',
 # Trainer 2026-12-24 00:00 Kabul: JS enums follow VBA precedents —
 # AggregationFunction->pivot (consolidation_function), alignment/
 # bullet/list-numbering->styles, conditional operator->conditional-
 # formatting, Word ProtectionType->track-changes (protection_type),
 # Word FieldType/FieldKind/EventType/SelectionMode->long/word doc
 # (field_type/field_code), DocumentProperty/Hyperlink JS follow
 # doc_property_type/hyperlink_type->powerpoint-deck, Excel filter
 # conditions + SpecialCell*->data-cleaning (special_cells_value).
 'aggregation_function_js':'pivot-analysis',
 'paragraph_horizontal_alignment_js':'styles-formatting',
 'horizontal_alignment_js':'styles-formatting',
 'vertical_alignment_js':'styles-formatting',
 'page_setup_vertical_alignment_js':'styles-formatting',
 'bullet_type_js':'styles-formatting',
 'list_numbering_js':'styles-formatting',
 'conditional_cell_value_operator_js':'conditional-formatting',
 'protection_type_js':'track-changes-review',
 'field_type_js':'long-document',
 'field_kind_js':'word-document',
 'event_type_js':'word-document',
 'selection_mode_js':'word-document',
 'document_property_type_js':'powerpoint-deck',
 'hyperlink_type_js':'powerpoint-deck',
 'date_filter_condition_js':'data-cleaning',
 'value_filter_condition_js':'data-cleaning',
 'special_cell_type_js':'data-cleaning',
 'special_cell_value_type_js':'data-cleaning',
 # Trainer 2026-12-24 06:37 Kabul: 23 new JS kinds (106 rows) routed
 # by VBA precedent, never host-default: sort/filter/insert-shift/
 # delete-shift/cell-value -> data-cleaning (sort_on/sort_method/
 # filter_action/insert_shift_direction/special_cell_type_js);
 # conditional_*_js -> conditional-formatting
 # (conditional_cell_value_operator_js); tab/list-level -> styles
 # (tab_alignment/list_type_js); Word search options/compatibility
 # -> word-document/long-document (find_wrap/compatibility_mode);
 # table vertical alignment -> table-styles (row_alignment);
 # subtotal location -> pivot-analysis (aggregation_function_js);
 # worksheet position -> workbook-protection (sheet_visibility_js);
 # Word binding type -> form-design-word (content_control_type_js).
 'sort_orientation_js':'data-cleaning','sort_on_js':'data-cleaning',
 'sort_method_js':'data-cleaning','filter_operator_js':'data-cleaning',
 'filter_datetime_specificity_js':'data-cleaning',
 'label_filter_condition_js':'data-cleaning',
 'insert_shift_direction_js':'data-cleaning',
 'delete_shift_direction_js':'data-cleaning',
 'cell_value_type_js':'data-cleaning',
 'conditional_data_bar_direction_js':'conditional-formatting',
 'conditional_data_bar_axis_format_js':'conditional-formatting',
 'conditional_text_operator_js':'conditional-formatting',
 'conditional_top_bottom_criterion_type_js':'conditional-formatting',
 'conditional_format_icon_rule_type_js':'conditional-formatting',
 'conditional_format_color_criterion_type_js':'conditional-formatting',
 'conditional_icon_criterion_operator_js':'conditional-formatting',
 'tab_leader_js':'styles-formatting','tab_alignment_js':'styles-formatting',
 'list_level_type_js':'styles-formatting',
 'search_option_js':'long-document',
 'compatibility_mode_js':'word-document',
 'table_vertical_alignment_js':'table-styles',
 'subtotal_location_type_js':'pivot-analysis',
 'worksheet_position_type_js':'workbook-protection',
 'binding_type_js':'form-design-word',
 # Trainer 2026-12-24 13:07 Kabul: collector to 10716 (cycles to
 # 315), 260 pending incl. first Office common-API records. Every
 # kind explicit by precedent, never host-default: paper/page/gutter
 # follow paper_size/page_orientation/gutter_style (print-setup);
 # error/async-result kinds follow error_value/cv_error
 # (error-diagnosis); show-as follows pivot_show_values_as;
 # named-item follows apply_names_order (named-ranges); number-format
 # category/border weight/theme id follow number_format/border_weight
 # /theme_color (styles-formatting); calculation state/type follow
 # calculation_mode/calculation_state; range value/coercion/value
 # format/table cells/custom-xml node follow range_value_data_type/
 # paste_data_type/custom_xml_node_type (data-cleaning); go-to/index
 # follow goto_item/index_type (long-document); bindings follow
 # binding_type_js/content_control_type_js (form-design-word);
 # settings/dialog/file-type follow save_options/file_format
 # (backup-recovery). Office add-in lifecycle/host kinds (host,
 # platform, startup, visibility, active view, document mode,
 # initialization reason, office event) have no dedicated bundled
 # skill; nearest is backup-recovery, the settings/app-state family
 # settings_methods_js belongs to (save_options precedent), NOT a
 # host guess. selection_mode_js is host-split in route() below.
 'paper_size_js':'print-setup','page_orientation_js':'print-setup',
 'gutter_position_js':'print-setup',
 'error_codes_js':'error-diagnosis','office_error_js':'error-diagnosis',
 'office_extension_error_codes_js':'error-diagnosis',
 'async_result_js':'error-diagnosis',
 'async_result_status_js':'error-diagnosis',
 'show_as_calculation_js':'pivot-analysis',
 'named_item_scope_js':'named-ranges','named_item_type_js':'named-ranges',
 'number_format_category_js':'styles-formatting',
 'border_weight_js':'styles-formatting','theme_id_js':'styles-formatting',
 'calculation_state_js':'excel-formulas',
 'calculation_type_js':'excel-formulas',
 'range_value_type_js':'data-cleaning','value_format_js':'data-cleaning',
 'coercion_type_js':'data-cleaning','table_cells_js':'data-cleaning',
 'custom_xml_node_type_js':'data-cleaning',
 'go_to_type_js':'long-document','index_js':'long-document',
 'bindings_methods_js':'form-design-word',
 'settings_methods_js':'backup-recovery',
 'dialog_methods_js':'backup-recovery',
 'dialog_options_js':'backup-recovery','file_type_js':'backup-recovery',
 'host_type_js':'backup-recovery','platform_type_js':'backup-recovery',
 'startup_behavior_js':'backup-recovery',
 'visibility_mode_js':'backup-recovery','active_view_js':'backup-recovery',
 'document_mode_js':'backup-recovery',
 'initialization_reason_js':'backup-recovery',
 'office_event_type_js':'backup-recovery',
 # Trainer 2026-12-24 20:07 Kabul: collector to 10903 (cycles to
 # 357), 187 pending, all Office common-API member kinds (42).
 # Routed by the families set at 13:07, never host-default:
 # bindings + their options/event-args follow bindings_methods_js/
 # binding_type_js (form-design-word); custom-XML parts/nodes and
 # their node event-args follow custom_xml_node_type_js, selected-
 # data options follow coercion_type_js/selection_mode_js(any),
 # TableData follows table_cells_js (data-cleaning); OfficeExtension
 # error/debug follow error_codes_js (error-diagnosis); go-to-by-id
 # follows go_to_type_js (long-document); ribbon tab/group/control
 # follow control_type (form-controls); context/document/file/slice/
 # settings/dialog/auth/ui and OfficeExtension client plumbing
 # (request context, client object/result, tracked objects, event
 # handlers, load options) are add-in app-state/lifecycle, the
 # settings_methods_js/dialog_methods_js family (backup-recovery).
 'binding_js':'form-design-word','matrix_binding_js':'form-design-word',
 'get_binding_data_options_js':'form-design-word',
 'set_binding_data_options_js':'form-design-word',
 'binding_selection_changed_event_args_js':'form-design-word',
 'binding_data_changed_event_args_js':'form-design-word',
 'custom_xml_node_js':'data-cleaning',
 'custom_xml_part_js':'data-cleaning',
 'custom_xml_parts_js':'data-cleaning',
 'custom_xml_prefix_mappings_js':'data-cleaning',
 'node_deleted_event_args_js':'data-cleaning',
 'node_replaced_event_args_js':'data-cleaning',
 'node_inserted_event_args_js':'data-cleaning',
 'get_selected_data_options_js':'data-cleaning',
 'set_selected_data_options_js':'data-cleaning',
 'table_data_js':'data-cleaning',
 'officeextension_error_js':'error-diagnosis',
 'debug_info_js':'error-diagnosis',
 'go_to_by_id_options_js':'long-document',
 'ribbon_js':'form-controls','tab_js':'form-controls',
 'group_js':'form-controls','control_js':'form-controls',
 'context_js':'backup-recovery','document_js':'backup-recovery',
 'file_js':'backup-recovery','file_properties_js':'backup-recovery',
 'slice_js':'backup-recovery',
 'settings_changed_event_args_js':'backup-recovery',
 'dialog_parent_message_received_event_args_js':'backup-recovery',
 'document_selection_changed_event_args_js':'backup-recovery',
 'auth_js':'backup-recovery','auth_options_js':'backup-recovery',
 'authcontext_js':'backup-recovery','ui_js':'backup-recovery',
 'client_request_context_js':'backup-recovery',
 'client_object_js':'backup-recovery',
 'client_result_js':'backup-recovery',
 'tracked_objects_js':'backup-recovery',
 'event_handlers_js':'backup-recovery',
 'event_handler_result_js':'backup-recovery',
 'load_option_js':'backup-recovery',
 # Trainer 2026-12-25 09:37 Kabul: collector to 11173, 249 pending
 # in 75 new Office common-API / Outlook kinds. Families as before,
 # never host-default: binding-creation options + TableBinding
 # follow binding_js (form-design-word); ribbon updater/context
 # menu follow ribbon_js (form-controls); sensitivity labels are
 # document protection (workbook-protection); everything else is
 # add-in app-state/lifecycle incl. Outlook mailbox/message/
 # appointment/recurrence/recipients/attachment/category/location
 # surface with no bundled Outlook skill, the settings_methods_js
 # family (backup-recovery).
 'add_binding_from_named_item_options_js':'form-design-word',
 'add_binding_from_prompt_options_js':'form-design-word',
 'add_binding_from_selection_options_js':'form-design-word',
 'table_binding_js':'form-design-word',
 'ribbon_updater_data_js':'form-controls',
 'context_menu_js':'form-controls',
 'sensitivity_js':'workbook-protection',
 'sensitivity_label_js':'workbook-protection',
 'sensitivity_label_details_js':'workbook-protection',
 'sensitivity_label_changed_event_args_js':'workbook-protection',
 'sensitivity_labels_catalog_js':'workbook-protection',
 'run_options_js':'backup-recovery','update_options_js':'backup-recovery',
 'request_url_header_info_js':'backup-recovery',
 'async_context_options_js':'backup-recovery',
 'dialog_message_options_js':'backup-recovery',
 'filter_type_js':'backup-recovery',
 'get_file_options_js':'backup-recovery',
 'save_settings_options_js':'backup-recovery',
 'context_information_js':'backup-recovery',
 'actions_js':'backup-recovery','addin_js':'backup-recovery',
 'roaming_settings_js':'backup-recovery',
 'notification_messages_js':'backup-recovery',
 'notification_message_action_js':'backup-recovery',
 'notification_message_details_js':'backup-recovery',
 'infobar_clicked_event_args_js':'backup-recovery',
 'infobar_details_js':'backup-recovery',
 'diagnostics_js':'backup-recovery',
 'custom_properties_js':'backup-recovery',
 'shared_properties_js':'backup-recovery',
 'session_data_js':'backup-recovery',
 'user_profile_js':'backup-recovery',
 'display_js':'backup-recovery','taskpane_js':'backup-recovery',
 'visibility_mode_changed_message_js':'backup-recovery',
 'urls_js':'backup-recovery',
 'drag_and_drop_event_args_js':'backup-recovery',
 'dragover_event_data_js':'backup-recovery',
 'drop_event_data_js':'backup-recovery',
 'dropped_item_details_js':'backup-recovery',
 'dropped_items_js':'backup-recovery',
 'selected_item_details_js':'backup-recovery',
 'mailbox_js':'backup-recovery','message_form_js':'backup-recovery',
 'appointment_form_js':'backup-recovery','body_js':'backup-recovery',
 'subject_js':'backup-recovery','from_js':'backup-recovery',
 'organizer_js':'backup-recovery','recipients_js':'backup-recovery',
 'recipients_changed_event_args_js':'backup-recovery',
 'recipients_changed_fields_js':'backup-recovery',
 'email_address_details_js':'backup-recovery',
 'email_user_js':'backup-recovery',
 'internet_headers_js':'backup-recovery',
 'attachment_content_js':'backup-recovery',
 'attachment_details_js':'backup-recovery',
 'attachment_details_compose_js':'backup-recovery',
 'attachments_changed_event_args_js':'backup-recovery',
 'categories_js':'backup-recovery',
 'category_details_js':'backup-recovery',
 'master_categories_js':'backup-recovery',
 'location_js':'backup-recovery','location_details_js':'backup-recovery',
 'enhanced_location_js':'backup-recovery',
 'enhanced_locations_changed_event_args_js':'backup-recovery',
 'time_js':'backup-recovery','series_time_js':'backup-recovery',
 'recurrence_js':'backup-recovery',
 'recurrence_changed_event_args_js':'backup-recovery',
 'appointment_time_changed_event_args_js':'backup-recovery',
 'delay_delivery_time_js':'backup-recovery',
 'smart_alerts_completed_js':'backup-recovery',
 # Trainer 2026-12-25 10:07 Kabul: collector to 11184 (+11, cycles
 # 436-438); EWS token + mailbox token status + OfficeRuntime
 # storage are add-in app-state, same backup-recovery family.
 'ews_js':'backup-recovery',
 'mailboxenums_tokenstatus_js':'backup-recovery',
 'officeruntime_storage_js':'backup-recovery',
 # Same cycle, collector grew mid-run to 11198 (+14 MailboxEnums
 # item/response/entity types): same Outlook app-state family.
 'mailboxenums_itemtype_js':'backup-recovery',
 'mailboxenums_responsetype_js':'backup-recovery',
 'mailboxenums_entitytype_js':'backup-recovery',
 # Trainer 2026-12-25 10:37 Kabul: collector to 11218 (+20, cycles
 # 442-444 MailboxEnums delegate-permissions/days/recipient-type):
 # same Outlook app-state family, no bundled Outlook skill.
 'mailboxenums_delegatepermissions_js':'backup-recovery',
 'mailboxenums_days_js':'backup-recovery',
 'mailboxenums_recipienttype_js':'backup-recovery',
 # Trainer 2026-12-25 11:37 Kabul: collector to 11229 (+11, cycles
 # 445-447 MailboxEnums week-number/OWA-view/source-property):
 # same Outlook app-state family, no bundled Outlook skill.
 'mailboxenums_weeknumber_js':'backup-recovery',
 'mailboxenums_owaview_js':'backup-recovery',
 'mailboxenums_sourceproperty_js':'backup-recovery',
 # Trainer 2026-12-25 12:07 Kabul: collector to 11239 (+10, cycles
 # 448-450 MailboxEnums attachment-type/recurrence-type/
 # attachment-status): same Outlook app-state family.
 'mailboxenums_attachmenttype_js':'backup-recovery',
 'mailboxenums_recurrencetype_js':'backup-recovery',
 'mailboxenums_attachmentstatus_js':'backup-recovery',
 # Same cycle, collector grew mid-run +10 (MailboxEnums
 # appointment-sensitivity/attachment-content-format/body-mode):
 # same Outlook app-state family.
 'mailboxenums_appointmentsensitivitytype_js':'backup-recovery',
 'mailboxenums_attachmentcontentformat_js':'backup-recovery',
 'mailboxenums_bodymode_js':'backup-recovery',
 # Trainer 2026-12-25 12:37 Kabul: collector to 11255 (+6, cycles
 # 454-456 MailboxEnums action-type/infobar-action-type/infobar-type):
 # same Outlook app-state family, no bundled Outlook skill.
 'mailboxenums_actiontype_js':'backup-recovery',
 'mailboxenums_infobaractiontype_js':'backup-recovery',
 'mailboxenums_infobartype_js':'backup-recovery',
 # Trainer 2026-12-25 13:07 Kabul: collector to 11273 (+18, cycles
 # 457-459 MailboxEnums item-notification-message-type/location-type/
 # month): same Outlook app-state family, no bundled Outlook skill.
 'mailboxenums_itemnotificationmessagetype_js':'backup-recovery',
 'mailboxenums_locationtype_js':'backup-recovery',
 'mailboxenums_month_js':'backup-recovery',
 # Trainer 2026-12-25 13:37 Kabul: collector to 11287 (+14, cycles
 # 460-462 MailboxEnums move-spam-item-to/open-location/rest-version):
 # same Outlook app-state family, no bundled Outlook skill.
 'mailboxenums_movespamitemto_js':'backup-recovery',
 'mailboxenums_openlocation_js':'backup-recovery',
 'mailboxenums_restversion_js':'backup-recovery',
 # Trainer 2026-12-25 14:37 Kabul: collector to 11323 (+36, cycles
 # 463-465 MailboxEnums save-location/send-mode-override/
 # category-color): same Outlook app-state family, no bundled
 # Outlook skill.
 'mailboxenums_savelocation_js':'backup-recovery',
 'mailboxenums_sendmodeoverride_js':'backup-recovery',
 'mailboxenums_categorycolor_js':'backup-recovery',
 # Trainer 2026-12-25 15:37 Kabul: collector to 11563 (+240, cycles
 # 466-471 MailboxEnums recurrence-time-zone, RecurrenceTimeZone/
 # RecurrenceProperties, AppointmentCompose/Read, MessageCompose):
 # same Outlook app-state family, no bundled Outlook skill.
 'mailboxenums_recurrencetimezone_js':'backup-recovery',
 'recurrencetimezone_js':'backup-recovery',
 'recurrenceproperties_js':'backup-recovery',
 'appointmentcompose_js':'backup-recovery',
 'appointmentread_js':'backup-recovery',
 'messagecompose_js':'backup-recovery',
 # Trainer 2026-12-25 16:07 Kabul: collector to 11648 (+85, cycles
 # 472-476 MessageRead/LoadedMessageRead/Entities +
 # RequirementSetSupport/FileProperties): same Outlook/Office
 # app-state family, no bundled Outlook skill.
 'messageread_js':'backup-recovery',
 'loadedmessageread_js':'backup-recovery',
 'entities_js':'backup-recovery',
 'requirementsetsupport_js':'backup-recovery',
 'fileproperties_js':'backup-recovery',
 # Trainer 2026-12-25 17:37 Kabul: collector to 11725 (+77, cycles
 # 477-499). Slide/SlideRange -> presentation-design (slide_layout
 # precedent); TextBinding -> form-design-word (binding_js family);
 # Table enum -> table-styles; RangeCoordinates -> data-cleaning
 # (range_value_type_js), RangeFormatConfiguration -> styles
 # (number_format_category_js); context-menu control/updater ->
 # form-controls (context_menu_js); device permission -> workbook-
 # protection (sensitivity family); add-in commands / lifecycle /
 # embedded session / Project view+fields / top-level Office
 # functions are add-in app-state (backup-recovery family).
 'slide_js':'presentation-design','sliderange_js':'presentation-design',
 'textbinding_js':'form-design-word','table_enum_js':'table-styles',
 'rangecoordinates_js':'data-cleaning',
 'rangeformatconfiguration_js':'styles-formatting',
 'contextmenucontrol_js':'form-controls',
 'contextmenuupdaterdata_js':'form-controls',
 'devicepermission_js':'workbook-protection',
 'devicepermissiontype_js':'workbook-protection',
 'addincommands_event_js':'backup-recovery',
 'addincommands_source_js':'backup-recovery',
 'addincommands_eventcompletedoptions_js':'backup-recovery',
 'beforedocumentclosenotification_js':'backup-recovery',
 'extensionlifecycle_js':'backup-recovery',
 'removehandleroptions_js':'backup-recovery',
 'onreadyoptions_js':'backup-recovery',
 'projectprojectfields_js':'backup-recovery',
 'projectviewtypes_js':'backup-recovery',
 'embeddedsession_js':'backup-recovery',
 'embeddedoptions_js':'backup-recovery',
 'requestcontextdebuginfo_js':'backup-recovery',
 'office_functions_js':'backup-recovery',
 # Trainer 2026-12-26 04:07 Kabul: collector to 13982; 958 non-duplicate
 # records skipped unknown-kind (256 kinds, Excel cell-value objects +
 # Word/PowerPoint JS object families). Explicit routes by precedent,
 # never host-default: cell error values -> error-diagnosis (error_value/
 # cv_error), other cell-value/linked-entity -> excel-database
 # (entitycellvalue); Word content controls -> form-design-word, comments/
 # tracked changes/annotations/critique/notes -> track-changes-review,
 # custom properties/document properties/settings -> backup-recovery,
 # custom-XML parts -> data-cleaning, fields/search -> long-document,
 # tables -> table-styles, list/paragraph-format/picture/shading/bullet
 # -> styles-formatting, remaining Word body/document/range/paragraph/
 # section/application objects -> word-document; PowerPoint shapes/
 # adjustments -> infographic-slides (shape_type_js), bindings ->
 # form-design-word, hyperlinks/tags -> powerpoint-deck, page setup/
 # margins -> print-setup, slides/layouts/masters/text/presentation ->
 # presentation-design (slide_js precedent).
 'powerpoint_customproperty_17_js':'backup-recovery','powerpoint_custompropertycollection_110_js':'backup-recovery',
 'powerpoint_custompropertycollection_17_js':'backup-recovery','powerpoint_documentproperties_17_js':'backup-recovery',
 'word_customproperty_js':'backup-recovery','word_custompropertycollection_js':'backup-recovery',
 'word_documentproperties_js':'backup-recovery','word_setting_js':'backup-recovery',
 'word_settingcollection_js':'backup-recovery',
 'powerpoint_customxmlpart_17_js':'data-cleaning','powerpoint_customxmlpartcollection_110_js':'data-cleaning',
 'powerpoint_customxmlpartcollection_17_js':'data-cleaning','powerpoint_customxmlpartscopedcollection_110_js':'data-cleaning',
 'powerpoint_customxmlpartscopedcollection_17_js':'data-cleaning','word_customxmlpart_js':'data-cleaning',
 'word_customxmlpartcollection_js':'data-cleaning','word_customxmlpartscopedcollection_js':'data-cleaning',
 'excel_blockederrorcellvalue_js':'error-diagnosis','excel_busyerrorcellvalue_js':'error-diagnosis',
 'excel_calcerrorcellvalue_js':'error-diagnosis','excel_connecterrorcellvalue_js':'error-diagnosis',
 'excel_div0errorcellvalue_js':'error-diagnosis','excel_externalerrorcellvalue_js':'error-diagnosis',
 'excel_fielderrorcellvalue_js':'error-diagnosis','excel_gettingdataerrorcellvalue_js':'error-diagnosis',
 'excel_nameerrorcellvalue_js':'error-diagnosis','excel_notavailableerrorcellvalue_js':'error-diagnosis',
 'excel_nullerrorcellvalue_js':'error-diagnosis','excel_numerrorcellvalue_js':'error-diagnosis',
 'excel_placeholdererrorcellvalue_js':'error-diagnosis','excel_referrorcellvalue_js':'error-diagnosis',
 'excel_spillerrorcellvalue_js':'error-diagnosis','excel_valueerrorcellvalue_js':'error-diagnosis',
 'excel_valuetypenotavailablecellvalue_js':'error-diagnosis',
 'excel_arraycellvalue_js':'excel-database','excel_booleancellvalue_js':'excel-database',
 'excel_cellvalueattributionattributes_js':'excel-database','excel_cellvalueextraproperties_js':'excel-database',
 'excel_cellvaluepropertymetadata_js':'excel-database','excel_cellvaluepropertymetadataexclusions_js':'excel-database',
 'excel_cellvalueproviderattributes_js':'excel-database','excel_doublecellvalue_js':'excel-database',
 'excel_emptycellvalue_js':'excel-database','excel_linkedentitycellvalue_js':'excel-database',
 'excel_linkedentityid_js':'excel-database','excel_referencecellvalue_js':'excel-database',
 'excel_rootreferencecellvalue_js':'excel-database','excel_stringcellvalue_js':'excel-database',
 'excel_webimagecellvalue_js':'excel-database',
 'powerpoint_binding_18_js':'form-design-word','powerpoint_bindingcollection_18_js':'form-design-word',
 'word_checkboxcontentcontrol_js':'form-design-word','word_comboboxcontentcontrol_js':'form-design-word',
 'word_contentcontrol_12_js':'form-design-word','word_contentcontrol_13_js':'form-design-word',
 'word_contentcontrol_14_js':'form-design-word','word_contentcontrol_15_js':'form-design-word',
 'word_contentcontrol_16_js':'form-design-word','word_contentcontrol_17_js':'form-design-word',
 'word_contentcontrol_19_js':'form-design-word','word_contentcontrol_js':'form-design-word',
 'word_contentcontroladdedeventargs_js':'form-design-word','word_contentcontrolcollection_13_js':'form-design-word',
 'word_contentcontrolcollection_15_js':'form-design-word','word_contentcontrolcollection_js':'form-design-word',
 'word_contentcontroldatachangedeventargs_js':'form-design-word','word_contentcontroldeletedeventargs_js':'form-design-word',
 'word_contentcontrolenteredeventargs_js':'form-design-word','word_contentcontrolexitedeventargs_js':'form-design-word',
 'word_contentcontrollistitem_js':'form-design-word','word_contentcontrollistitemcollection_js':'form-design-word',
 'word_contentcontroloptions_js':'form-design-word','word_contentcontrolselectionchangedeventargs_js':'form-design-word',
 'word_dropdownlistcontentcontrol_js':'form-design-word',
 'powerpoint_adjustments_110_js':'infographic-slides','powerpoint_shape_110_js':'infographic-slides',
 'powerpoint_shape_13_js':'infographic-slides','powerpoint_shape_14_js':'infographic-slides',
 'powerpoint_shape_15_js':'infographic-slides','powerpoint_shape_17_js':'infographic-slides',
 'powerpoint_shape_18_js':'infographic-slides','powerpoint_shapeaddoptions_js':'infographic-slides',
 'powerpoint_shapecollection_13_js':'infographic-slides','powerpoint_shapecollection_14_js':'infographic-slides',
 'powerpoint_shapecollection_18_js':'infographic-slides','powerpoint_shapegetimageoptions_110_js':'infographic-slides',
 'powerpoint_shapegroup_110_js':'infographic-slides','powerpoint_shapegroup_18_js':'infographic-slides',
 'powerpoint_shapelineformat_js':'infographic-slides','powerpoint_shapescopedcollection_18_js':'infographic-slides',
 'powerpoint_shapescopedcollection_js':'infographic-slides',
 'word_field_14_js':'long-document','word_field_15_js':'long-document',
 'word_fieldcollection_14_js':'long-document','word_fieldcollection_15_js':'long-document',
 'word_searchoptions_js':'long-document',
 'powerpoint_hyperlink_110_js':'powerpoint-deck','powerpoint_hyperlink_16_js':'powerpoint-deck',
 'powerpoint_hyperlinkaddoptions_110_js':'powerpoint-deck','powerpoint_hyperlinkcollection_110_js':'powerpoint-deck',
 'powerpoint_hyperlinkcollection_16_js':'powerpoint-deck','powerpoint_hyperlinkscopedcollection_110_js':'powerpoint-deck',
 'powerpoint_tag_js':'powerpoint-deck','powerpoint_tagcollection_js':'powerpoint-deck',
 'powerpoint_addslideoptions_js':'presentation-design','powerpoint_createpresentation_js':'presentation-design',
 'powerpoint_insertslideoptions_js':'presentation-design','powerpoint_placeholderformat_18_js':'presentation-design',
 'powerpoint_presentation_110_js':'presentation-design','powerpoint_presentation_12_js':'presentation-design',
 'powerpoint_presentation_13_js':'presentation-design','powerpoint_presentation_15_js':'presentation-design',
 'powerpoint_presentation_17_js':'presentation-design','powerpoint_presentation_18_js':'presentation-design',
 'powerpoint_slide_110_js':'presentation-design','powerpoint_slide_12_js':'presentation-design',
 'powerpoint_slide_13_js':'presentation-design','powerpoint_slide_15_js':'presentation-design',
 'powerpoint_slide_16_js':'presentation-design','powerpoint_slide_17_js':'presentation-design',
 'powerpoint_slide_18_js':'presentation-design','powerpoint_slidebackground_110_js':'presentation-design',
 'powerpoint_slidecollection_110_js':'presentation-design','powerpoint_slidecollection_12_js':'presentation-design',
 'powerpoint_slidecollection_13_js':'presentation-design','powerpoint_slidegetimageoptions_18_js':'presentation-design',
 'powerpoint_slidelayout_110_js':'presentation-design','powerpoint_slidelayout_17_js':'presentation-design',
 'powerpoint_slidelayout_18_js':'presentation-design','powerpoint_slidelayout_js':'presentation-design',
 'powerpoint_slidelayoutbackground_110_js':'presentation-design','powerpoint_slidelayoutcollection_js':'presentation-design',
 'powerpoint_slidemaster_110_js':'presentation-design','powerpoint_slidemaster_17_js':'presentation-design',
 'powerpoint_slidemaster_js':'presentation-design','powerpoint_slidemasterbackground_110_js':'presentation-design',
 'powerpoint_slidemastercollection_js':'presentation-design','powerpoint_slidescopedcollection_110_js':'presentation-design',
 'powerpoint_slidescopedcollection_js':'presentation-design','powerpoint_textframe_14_js':'presentation-design',
 'powerpoint_textframe_15_js':'presentation-design','powerpoint_textrange_110_js':'presentation-design',
 'powerpoint_textrange_14_js':'presentation-design','powerpoint_textrange_15_js':'presentation-design',
 'powerpoint_textrun_18_js':'presentation-design',
 'powerpoint_margins_19_js':'print-setup','powerpoint_pagesetup_110_js':'print-setup',
 'powerpoint_bulletformat_110_js':'styles-formatting','powerpoint_bulletformat_js':'styles-formatting',
 'powerpoint_paragraphformat_110_js':'styles-formatting','powerpoint_paragraphformat_14_js':'styles-formatting',
 'word_inlinepicture_12_js':'styles-formatting','word_inlinepicture_13_js':'styles-formatting',
 'word_inlinepicture_js':'styles-formatting','word_inlinepicturecollection_13_js':'styles-formatting',
 'word_inlinepicturecollection_js':'styles-formatting','word_list_js':'styles-formatting',
 'word_listcollection_js':'styles-formatting','word_listitem_js':'styles-formatting',
 'word_paragraphformat_js':'styles-formatting','word_shading_js':'styles-formatting',
 'powerpoint_table_18_js':'table-styles','powerpoint_table_19_js':'table-styles',
 'powerpoint_tableaddoptions_18_js':'table-styles','powerpoint_tableaddoptions_19_js':'table-styles',
 'powerpoint_tablecell_18_js':'table-styles','powerpoint_tablecell_19_js':'table-styles',
 'powerpoint_tablecellcollection_18_js':'table-styles','powerpoint_tablecellmargins_18_js':'table-styles',
 'powerpoint_tablecellproperties_18_js':'table-styles','powerpoint_tableclearoptions_19_js':'table-styles',
 'powerpoint_tablecolumn_19_js':'table-styles','powerpoint_tablecolumncollection_19_js':'table-styles',
 'powerpoint_tablecolumnproperties_18_js':'table-styles','powerpoint_tablemergedareaproperties_18_js':'table-styles',
 'powerpoint_tablerow_19_js':'table-styles','powerpoint_tablerowcollection_19_js':'table-styles',
 'powerpoint_tablerowproperties_18_js':'table-styles','word_table_14_js':'table-styles',
 'word_table_15_js':'table-styles','word_table_js':'table-styles',
 'word_tablecell_14_js':'table-styles','word_tablecell_js':'table-styles',
 'word_tablecellcollection_js':'table-styles','word_tablecollection_js':'table-styles',
 'word_tablerow_14_js':'table-styles','word_tablerow_15_js':'table-styles',
 'word_tablerow_js':'table-styles','word_tablerowcollection_js':'table-styles',
 'word_annotation_js':'track-changes-review','word_annotationclickedeventargs_js':'track-changes-review',
 'word_annotationcollection_js':'track-changes-review','word_annotationhoveredeventargs_js':'track-changes-review',
 'word_annotationinsertedeventargs_js':'track-changes-review','word_annotationpopupactioneventargs_js':'track-changes-review',
 'word_annotationremovedeventargs_js':'track-changes-review','word_annotationset_js':'track-changes-review',
 'word_comment_js':'track-changes-review','word_commentcollection_js':'track-changes-review',
 'word_commentcontentrange_js':'track-changes-review','word_commentreply_js':'track-changes-review',
 'word_commentreplycollection_js':'track-changes-review','word_critique_18_js':'track-changes-review',
 'word_critique_js':'track-changes-review','word_critiqueannotation_js':'track-changes-review',
 'word_critiquepopupoptions_js':'track-changes-review','word_noteitem_js':'track-changes-review',
 'word_noteitemcollection_js':'track-changes-review','word_trackedchange_js':'track-changes-review',
 'word_trackedchangecollection_js':'track-changes-review',
 'word_application_13_js':'word-document','word_application_15_js':'word-document',
 'word_application_16_js':'word-document','word_body_12_js':'word-document',
 'word_body_13_js':'word-document','word_body_14_js':'word-document',
 'word_body_15_js':'word-document','word_body_16_js':'word-document',
 'word_body_js':'word-document','word_document_13_js':'word-document',
 'word_document_14_js':'word-document','word_document_15_js':'word-document',
 'word_document_16_js':'word-document','word_document_17_js':'word-document',
 'word_document_18_js':'word-document','word_document_js':'word-document',
 'word_documentcreated_js':'word-document','word_gettextoptions_js':'word-document',
 'word_insertfileoptions_16_js':'word-document','word_insertfileoptions_17_js':'word-document',
 'word_insertfileoptions_js':'word-document','word_paragraph_13_js':'word-document',
 'word_paragraph_14_js':'word-document','word_paragraph_15_js':'word-document',
 'word_paragraph_16_js':'word-document','word_paragraph_17_js':'word-document',
 'word_paragraph_js':'word-document','word_paragraphaddedeventargs_js':'word-document',
 'word_paragraphchangedeventargs_js':'word-document','word_paragraphcollection_13_js':'word-document',
 'word_paragraphcollection_js':'word-document','word_paragraphdeletedeventargs_js':'word-document',
 'word_range_12_js':'word-document','word_range_13_js':'word-document',
 'word_range_14_js':'word-document','word_range_15_js':'word-document',
 'word_range_16_js':'word-document','word_range_18_js':'word-document',
 'word_range_js':'word-document','word_rangecollection_13_js':'word-document',
 'word_rangecollection_js':'word-document','word_requestcontext_js':'word-document',
 'word_section_13_js':'word-document','word_section_js':'word-document',
 'word_sectioncollection_13_js':'word-document','word_sectioncollection_js':'word-document'}

# 'office' is the Office Common API (all hosts): embed host='any',
# the only cross-host value KnowledgeCorpus.CanonicalHost accepts
# besides Excel/Word/PowerPoint; host='Office' would be rejected
# at load and the records silently unreachable.
APPS = {'excel': 'Excel', 'word': 'Word', 'powerpoint': 'PowerPoint',
        'office': 'any'}
REQUIRED = {  # field -> max chars
    'id': 200, 'kind': 100, 'name': 200, 'category': 200,
    'prompt_en': 1000, 'prompt_fa': 1000, 'answer_en': 4000,
    'guidance': 4000, 'source': 1000, 'license_note': 500}

# Rumi/Indic-Siyaq/Ottoman-Siyaq numerals and honorific
# ligatures fold/expand like the trainer (ui0637d26;
# corpus 0x): NFKC leaves them, so the glyph spelling
# keyed apart from the decimal/phrase spelling (the
# honorific was dropped whole). Placeholder/rupee
# mark/marratan stay symbols.
_GLYPH_FOLD = {}
for _i, _v in enumerate(
        [str(n) for n in range(1, 10)]
        + [str(n * 10) for n in range(1, 10)]
        + [str(n * 100) for n in range(1, 10)]
        + ['1\u20442', '1\u20444', '1\u20443',
           '2\u20443']):
    _GLYPH_FOLD[0x10e60 + _i] = _v
for _i, _v in enumerate(
        [str(n) for n in range(1, 10)]
        + [str(n * 10) for n in range(1, 10)]
        + [str(n * 100) for n in range(1, 10)]
        + [str(n * 1000) for n in range(1, 10)]
        + [str(n * 10000) for n in range(1, 10)]
        + ['100000', '200000', '100000', '10000000',
           '20000000']
        + [str(n) for n in range(1, 10)]
        + [None, '1\u20444', '1\u20442', '3\u20444',
           None, '1', '2', '10000', '100000']):
    if _v is not None:
        _GLYPH_FOLD[0x1ec71 + _i] = _v
for _i, _v in enumerate(
        [str(n) for n in range(1, 10)]
        + [str(n * 10) for n in range(1, 10)]
        + [str(n * 100) for n in range(1, 10)]
        + [str(n * 1000) for n in range(1, 10)]
        + [str(n * 10000) for n in range(1, 10)]
        + [None] + [str(n) for n in range(2, 11)]
        + ['400', '600', '2000', '10000',
           '1\u20442', '1\u20446']):
    if _v is not None:
        _GLYPH_FOLD[0x1ed01 + _i] = _v
for _i, _v in enumerate([
        'رحمه الله', 'رضي الله عنه', 'رضي الله عنها',
        'رضي الله عنهم', 'رضي الله عنهما',
        'رضي الله عنهن', 'صلى الله عليه وآله',
        'عليه السلام', 'عليهم السلام',
        'عليهما السلام', 'عليه الصلاة والسلام',
        'قدس سره', 'صلى الله عليه وآله وسلم',
        'عليها السلام', 'تبارك وتعالى', 'رحمهم الله']):
    _GLYPH_FOLD[0xfd40 + _i] = _v
_GLYPH_FOLD[0xfdcf] = 'سلامه علینا'
# Arabic mathematical operators + afghani sign +
# Arabic-Indic roots fold like the trainer
# (ui0737d26; corpus 0x): the glyph spelling keyed
# apart from the letter/word/root spelling.
_GLYPH_FOLD[0x1eef0] = 'مح'
_GLYPH_FOLD[0x1eef1] = 'حد'
_GLYPH_FOLD[0x060b] = ' افغانی'
_GLYPH_FOLD[0x0606] = '\u221b'
_GLYPH_FOLD[0x0607] = '\u221c'
# Main-block Arabic extended letters U+067a-U+06bf
# fold to the base letter like the trainer
# (ui1407d26; corpus 0x every folded letter;
# tteh/peh/tcheh/ddal/rreh/jeh/keheh/gaf, ng/ngoeh
# and hah-hamza U+0681 stay distinct).
for _cps, _base in [
        ((0x067a,), '\u0679'),
        ((0x067b, 0x0680), '\u0628'),
        ((0x067c, 0x067d, 0x067f), '\u062a'),
        ((0x0682, 0x0685), '\u062d'),
        ((0x0683,) + tuple(range(0x06b9, 0x06be)),
         '\u0646'),
        ((0x0684,) + tuple(range(0x0689, 0x068d))
         + tuple(range(0x068e, 0x0691)), '\u062f'),
        ((0x0687, 0x06bf), '\u0686'),
        ((0x068d,), '\u0688'),
        (tuple(range(0x0692, 0x0698)) + (0x0699,),
         '\u0631'),
        (tuple(range(0x069a, 0x069d)), '\u0633'),
        ((0x069d, 0x069e), '\u0635'),
        ((0x069f,), '\u0637'),
        ((0x06a0,), '\u0639'),
        (tuple(range(0x06a1, 0x06a6)), '\u0641'),
        ((0x06a6,), '\u067e'),
        ((0x06a7, 0x06a8), '\u0642'),
        ((0x06ac, 0x06ae), '\u06a9'),
        ((0x06b0,) + tuple(range(0x06b2, 0x06b5)),
         '\u06af'),
        (tuple(range(0x06b5, 0x06b9)), '\u0644')]:
    for _cp in _cps:
        _GLYPH_FOLD[_cp] = _base
# Latin ligatures expand and stroke/thorn/eth
# letters fold to ASCII like the trainer
# (ui1507d26; corpus 0x): the ligature spelling
# deduped apart from the expanded spelling.
# Ij/long-s already fold via NFKC, sharp-s and
# final sigma via casefold.
for _cp, _v in [(0x00e6, 'ae'), (0x00c6, 'ae'),
                (0x0153, 'oe'), (0x0152, 'oe'),
                (0x00fe, 'th'), (0x00de, 'th'),
                (0x00f8, 'o'), (0x00d8, 'o'),
                (0x0111, 'd'), (0x0110, 'd'),
                (0x00f0, 'd'), (0x00d0, 'd'),
                (0x0142, 'l'), (0x0141, 'l'),
                # Remaining stroke/dotless Latin
                # (ui1537d26; corpus 0x): h/t/b
                # stroke, eng, kra, florin-f and
                # dotless i keyed apart from the
                # plain spelling like o/d/l stroke.
                (0x0127, 'h'), (0x0126, 'h'),
                (0x0167, 't'), (0x0166, 't'),
                (0x0180, 'b'), (0x0243, 'b'),
                (0x014b, 'n'), (0x014a, 'n'),
                (0x0138, 'k'), (0x0192, 'f'),
                (0x0191, 'f'), (0x0131, 'i'),
                # Hook/horn/bar/open Latin siblings
                # (ui1637d26; corpus 0x): b/c/d/g/k/
                # l/n/p/t/v/y/z hook, i/o stroke-bar,
                # o/u horn, open o/e, schwa, wynn and
                # oi/esh/ezh keyed apart from the
                # plain spelling like the trainer.
                (0x0181, 'b'), (0x0253, 'b'),
                (0x0187, 'c'), (0x0188, 'c'),
                (0x018a, 'd'), (0x0257, 'd'),
                (0x0193, 'g'), (0x0260, 'g'),
                (0x0198, 'k'), (0x0199, 'k'),
                (0x026c, 'l'),
                (0x019d, 'n'), (0x0272, 'n'),
                (0x01a4, 'p'), (0x01a5, 'p'),
                (0x01ab, 't'), (0x01ac, 't'),
                (0x01ad, 't'), (0x01ae, 't'),
                (0x01b2, 'v'), (0x028b, 'v'),
                (0x01b3, 'y'), (0x01b4, 'y'),
                (0x01b5, 'z'), (0x01b6, 'z'),
                (0x0197, 'i'), (0x0268, 'i'),
                (0x0186, 'o'), (0x0254, 'o'),
                (0x019f, 'o'), (0x0275, 'o'),
                (0x01a0, 'o'), (0x01a1, 'o'),
                (0x01af, 'u'), (0x01b0, 'u'),
                (0x0190, 'e'), (0x025b, 'e'),
                (0x018f, 'e'), (0x0259, 'e'),
                (0x01bf, 'w'), (0x01f7, 'w'),
                (0x01a2, 'oi'), (0x01a3, 'oi'),
                (0x01a9, 'sh'), (0x0283, 'sh'),
                (0x01b7, 'zh'), (0x0292, 'zh'),
                # Turned/reversed/small-capital/
                # topbar IPA Latin (ui1707d26;
                # corpus 0x): alpha/turned-a,
                # b/d topbar, reversed e/schwa-hook,
                # small-capital g/h/i/n/r/b/l/y,
                # j/k/m/n/r/s/t/u/v/w/y/z turned,
                # retroflex/curl/hook and dz/ts/
                # tsh/tc/ls/lz/hv/oe ligatures
                # keyed apart from the plain
                # spelling like the hook class.
                (0x0250, 'a'), (0x0251, 'a'),
                (0x0252, 'a'), (0x0182, 'b'),
                (0x0183, 'b'), (0x0299, 'b'),
                (0x0189, 'd'), (0x0256, 'd'),
                (0x018b, 'd'), (0x018c, 'd'),
                (0x018e, 'e'), (0x01dd, 'e'),
                (0x0258, 'e'), (0x025a, 'e'),
                (0x025c, 'e'), (0x025d, 'e'),
                (0x025e, 'e'), (0x029a, 'e'),
                (0x0262, 'g'), (0x029b, 'g'),
                (0x0266, 'h'), (0x0267, 'h'),
                (0x029c, 'h'), (0x0269, 'i'),
                (0x026a, 'i'), (0x0248, 'j'),
                (0x0249, 'j'), (0x025f, 'j'),
                (0x0284, 'j'), (0x029d, 'j'),
                (0x029e, 'k'), (0x029f, 'l'),
                (0x019c, 'm'), (0x026f, 'm'),
                (0x0270, 'm'), (0x0271, 'm'),
                (0x019e, 'n'), (0x0273, 'n'),
                (0x0274, 'n'), (0x0279, 'r'),
                (0x027a, 'r'), (0x027b, 'r'),
                (0x027c, 'r'), (0x027d, 'r'),
                (0x027e, 'r'), (0x027f, 'r'),
                (0x0280, 'r'), (0x0281, 'r'),
                (0x0282, 's'), (0x0287, 't'),
                (0x0288, 't'), (0x01b1, 'u'),
                (0x0289, 'u'), (0x028a, 'u'),
                (0x028c, 'v'), (0x028d, 'w'),
                (0x028e, 'y'), (0x028f, 'y'),
                (0x0290, 'z'), (0x0291, 'z'),
                (0x01aa, 'sh'), (0x0285, 'sh'),
                (0x0286, 'sh'), (0x01b8, 'zh'),
                (0x01b9, 'zh'), (0x01ba, 'zh'),
                (0x0293, 'zh'), (0x0276, 'oe'),
                (0x0195, 'hv'), (0x02a3, 'dz'),
                (0x02a5, 'dz'), (0x02a4, 'dzh'),
                (0x02a6, 'ts'), (0x02a7, 'tsh'),
                (0x02a8, 'tc'), (0x02aa, 'ls'),
                (0x02ab, 'lz'),
                # Remaining IPA/Latin-Ext-B folds
                # (ui1737d26; corpus 0x): c-curl,
                # gamma, rams-horn/closed-omega,
                # turned-h/fishhook, l-tilde/bar/
                # lambda-stroke, phi, q-hook, iota
                # keyed apart from plain spelling.
                (0x0255, 'c'), (0x0263, 'g'),
                (0x0194, 'g'), (0x0264, 'o'),
                (0x0277, 'o'), (0x0265, 'h'),
                (0x02ae, 'h'), (0x02af, 'h'),
                (0x026b, 'l'), (0x019a, 'l'),
                (0x019b, 'l'), (0x0278, 'f'),
                (0x02a0, 'q'), (0x0196, 'i'),
                # Small-capital Latin + script-g/
                # retroflex-l/lezh folds
                # (ui1807d26; corpus 0x): the
                # small-capital spelling keyed
                # apart from the plain spelling.
                (0x1d00, 'a'), (0x1d01, 'ae'),
                (0x1d02, 'ae'), (0x1d03, 'b'),
                (0x1d04, 'c'), (0x1d05, 'd'),
                (0x1d06, 'd'), (0x1d07, 'e'),
                (0x1d08, 'e'), (0x1d09, 'i'),
                (0x1d0a, 'j'), (0x1d0b, 'k'),
                (0x1d0c, 'l'), (0x1d0d, 'm'),
                (0x1d0e, 'n'), (0x1d0f, 'o'),
                (0x1d10, 'o'), (0x1d11, 'o'),
                (0x1d12, 'o'), (0x1d13, 'o'),
                (0x1d14, 'oe'), (0x1d15, 'ou'),
                (0x1d16, 'o'), (0x1d17, 'o'),
                (0x1d18, 'p'), (0x1d19, 'r'),
                (0x1d1a, 'r'), (0x1d1b, 't'),
                (0x1d1c, 'u'), (0x1d1d, 'u'),
                (0x1d1e, 'u'), (0x1d1f, 'm'),
                (0x1d20, 'v'), (0x1d21, 'w'),
                (0x1d22, 'z'), (0x1d23, 'zh'),
                (0xa730, 'f'), (0xa731, 's'),
                (0x0261, 'g'), (0x026d, 'l'),
                (0x026e, 'l'),
                # Modifier-letter remnants NFKC
                # leaves + OU/heng/tz (ui1837d26;
                # corpus 0x): modifier spelling
                # keyed apart from plain spelling.
                (0x1d2f, 'b'), (0x1d3b, 'n'),
                (0x0222, 'ou'), (0x0223, 'ou'),
                (0x1d3d, 'ou'), (0x1d54, 'o'),
                (0x1d55, 'o'), (0x1d59, 'u'),
                (0x1d4e, 'i'), (0x1da7, 'i'),
                # Small-cap I-stroke / l-palatal
                # hook (ui0737d27; corpus 0x):
                # trainer folds U+1D7B/U+1D85 like
                # modifier twins U+1DA7/U+1DAA,
                # this table missed both.
                (0x1d7b, 'i'), (0x1d85, 'l'),
                (0x1daa, 'l'), (0xa726, 'h'),
                (0xa727, 'h'), (0xa728, 'tz'),
                (0xa729, 'tz'),
                # Medieval digraphs AA/AO/AU/AV/AY/
                # OO/VY (ui1907d26; corpus 0x):
                # NFKC leaves them, so the digraph
                # spelling keyed apart from the
                # expanded spelling like OU/tz.
                (0xa732, 'aa'), (0xa733, 'aa'),
                (0xa734, 'ao'), (0xa735, 'ao'),
                (0xa736, 'au'), (0xa737, 'au'),
                (0xa738, 'av'), (0xa739, 'av'),
                (0xa73a, 'av'), (0xa73b, 'av'),
                (0xa73c, 'ay'), (0xa73d, 'ay'),
                (0xa74e, 'oo'), (0xa74f, 'oo'),
                (0xa760, 'vy'), (0xa761, 'vy'),
                # Medieval stroke letters c/k/l/o
                # (ui1937d26; corpus 0x): reversed-
                # c-dot, k-stroke variants, broken/
                # high-stroke l and o-stroke/loop
                # keyed apart from plain spelling.
                (0xa73e, 'c'), (0xa73f, 'c'),
                (0xa740, 'k'), (0xa741, 'k'),
                (0xa742, 'k'), (0xa743, 'k'),
                (0xa744, 'k'), (0xa745, 'k'),
                (0xa746, 'l'), (0xa747, 'l'),
                (0xa748, 'l'), (0xa749, 'l'),
                (0xa74a, 'o'), (0xa74b, 'o'),
                (0xa74c, 'o'), (0xa74d, 'o'),
                # Medieval p/q/r/rum/v
                # (ui2007d26; corpus 0x): p stroke/
                # flourish/squirrel-tail, q stroke,
                # r/rum rotunda and v diagonal-
                # stroke keyed apart from plain.
                (0xa750, 'p'), (0xa751, 'p'),
                (0xa752, 'p'), (0xa753, 'p'),
                (0xa754, 'p'), (0xa755, 'p'),
                (0xa756, 'q'), (0xa757, 'q'),
                (0xa758, 'q'), (0xa759, 'q'),
                (0xa75a, 'r'), (0xa75b, 'r'),
                (0xa75c, 'rum'), (0xa75d, 'rum'),
                (0xa75e, 'v'), (0xa75f, 'v'),
                # Medieval z/thorn/vend/et/is/con
                # (ui2037d26; corpus 0x): visigothic
                # z, thorn-stroke, vend and the
                # et/is/con scribal abbreviations
                # keyed apart from spelled-out.
                (0xa762, 'z'), (0xa763, 'z'),
                (0xa764, 'th'), (0xa765, 'th'),
                (0xa766, 'th'), (0xa767, 'th'),
                (0xa768, 'v'), (0xa769, 'v'),
                (0xa76a, 'et'), (0xa76b, 'et'),
                (0xa76c, 'is'), (0xa76d, 'is'),
                (0xa76e, 'con'), (0xa76f, 'con'),
                # Medieval modifier-us/-um
                # (ui2107d26; corpus 0x): A770
                # NFKC-folds to A76F after this
                # table runs, so it keyed apart
                # from 'con' here while the
                # trainer graded it 'con'; the
                # dum/lum/mum/num/rum/tum/um
                # abbreviations keyed apart from
                # spelled-out like et/is/con.
                (0xa770, 'con'), (0xa771, 'dum'),
                (0xa772, 'lum'), (0xa773, 'mum'),
                (0xa774, 'num'), (0xa775, 'rum'),
                (0xa776, 'rum'), (0xa777, 'tum'),
                (0xa778, 'um'),
                # Insular/turned Latin d/f/g/l/r/s/t
                # (ui2137d26; corpus 0x): keyed apart
                # from the plain spelling like vend.
                (0xa779, 'd'), (0xa77a, 'd'),
                (0xa77b, 'f'), (0xa77c, 'f'),
                (0xa77d, 'g'), (0xa77e, 'g'),
                (0xa77f, 'g'), (0xa780, 'l'),
                (0xa781, 'l'), (0xa782, 'r'),
                (0xa783, 'r'), (0xa784, 's'),
                (0xa785, 's'), (0xa786, 't'),
                (0xa787, 't'),
                # Modifier/saltillo/turned-h/bar/
                # palatal/flourish/stroke Latin and
                # Volapuk AE/OE/UE U+A788-A79F
                # (ui2207d26; corpus 0x): keyed apart
                # from the ASCII/plain/expanded
                # spelling like the insular class.
                (0xa788, '^'), (0xa789, ':'),
                (0xa78a, '='), (0xa78b, "'"),
                (0xa78c, "'"), (0xa78d, 'h'),
                (0xa78e, 'l'), (0xa78f, '.'),
                (0xa790, 'n'), (0xa791, 'n'),
                (0xa792, 'c'), (0xa793, 'c'),
                (0xa794, 'c'), (0xa795, 'h'),
                (0xa796, 'b'), (0xa797, 'b'),
                (0xa798, 'f'), (0xa799, 'f'),
                (0xa79a, 'ae'), (0xa79b, 'ae'),
                (0xa79c, 'oe'), (0xa79d, 'oe'),
                (0xa79e, 'ue'), (0xa79f, 'ue'),
                # Oblique-stroke/hook/script/belt/
                # small-capital/turned/crossed-tail/
                # chi/beta/omega Latin U+A7A0-A7B7
                # (ui2237d26; corpus 0x): keyed apart
                # from the ASCII/plain spelling like
                # the stroke class. Chi folds to x,
                # beta to b, omega to o.
                (0xa7a0, 'g'), (0xa7a1, 'g'),
                (0xa7a2, 'k'), (0xa7a3, 'k'),
                (0xa7a4, 'n'), (0xa7a5, 'n'),
                (0xa7a6, 'r'), (0xa7a7, 'r'),
                (0xa7a8, 's'), (0xa7a9, 's'),
                (0xa7aa, 'h'), (0xa7ab, 'e'),
                (0xa7ac, 'g'), (0xa7ad, 'l'),
                (0xa7ae, 'i'), (0xa7af, 'q'),
                (0xa7b0, 'k'), (0xa7b1, 't'),
                (0xa7b2, 'j'), (0xa7b3, 'x'),
                (0xa7b4, 'b'), (0xa7b5, 'b'),
                (0xa7b6, 'o'), (0xa7b7, 'o'),
                # Stroke/glottal/old-polish/
                # anglicana/palatal-hook/stroke-
                # overlay/closed-insular/double-
                # thorn/double-wynn/middle-scots/
                # sigmoid Latin U+A7B8-A7CA +
                # U+A7D0-A7D9 assigned (ui2337d26;
                # corpus 0x): keyed apart from the
                # ASCII/plain spelling like the
                # omega class. Double thorn/wynn
                # expand like thorn/ae.
                (0xa7b8, 'u'), (0xa7b9, 'u'),
                (0xa7ba, 'a'), (0xa7bb, 'a'),
                (0xa7bc, 'i'), (0xa7bd, 'i'),
                (0xa7be, 'u'), (0xa7bf, 'u'),
                (0xa7c0, 'o'), (0xa7c1, 'o'),
                (0xa7c2, 'w'), (0xa7c3, 'w'),
                (0xa7c4, 'c'), (0xa7c5, 's'),
                (0xa7c6, 'z'), (0xa7c7, 'd'),
                (0xa7c8, 'd'), (0xa7c9, 's'),
                (0xa7ca, 's'), (0xa7d0, 'g'),
                (0xa7d1, 'g'), (0xa7d3, 'thth'),
                (0xa7d5, 'ww'), (0xa7d6, 's'),
                (0xa7d7, 's'), (0xa7d8, 's'),
                (0xa7d9, 's'),
                # Modifier/reversed-half-h/
                # sideways-i/epigraphic Latin
                # U+A7F2-A7FF assigned (ui0007d27;
                # corpus 0x): keyed apart from the
                # plain spelling like the sigmoid
                # class. Modifier OE expands.
                (0xa7f2, 'c'), (0xa7f3, 'f'),
                (0xa7f4, 'q'), (0xa7f5, 'h'),
                (0xa7f6, 'h'), (0xa7f7, 'i'),
                (0xa7f8, 'h'), (0xa7f9, 'oe'),
                (0xa7fa, 'm'), (0xa7fb, 'f'),
                (0xa7fc, 'p'), (0xa7fd, 'm'),
                (0xa7fe, 'i'), (0xa7ff, 'm'),
                # Latin Extended-E U+AB30-U+AB44
                # (ui0107d27; corpus 0x): first
                # foldable Latin block past U+A800,
                # keyed apart from the plain
                # spelling like the epigraphic
                # class. AE/OE forms expand.
                (0xab30, 'a'), (0xab31, 'ae'),
                (0xab32, 'e'), (0xab33, 'e'),
                (0xab34, 'e'), (0xab35, 'f'),
                (0xab36, 'g'), (0xab37, 'l'),
                (0xab38, 'l'), (0xab39, 'l'),
                (0xab3a, 'm'), (0xab3b, 'n'),
                (0xab3c, 'n'), (0xab3d, 'o'),
                (0xab3e, 'o'), (0xab3f, 'o'),
                (0xab40, 'oe'), (0xab41, 'oe'),
                (0xab42, 'oe'), (0xab43, 'oe'),
                (0xab44, 'oe'),
                # Latin Extended-E U+AB45-U+AB69
                # assigned (ui0137d27; corpus 0x):
                # stirrup/double/script r, baseline
                # esh, ui/uo/oe forms, chi/x,
                # modifier heng/l/u/w, yat, dz/ts
                # digraphs, keyed apart from the
                # plain spelling like the barred
                # class. Sk breve/tacks stay symbols.
                (0xab45, 'r'), (0xab46, 'r'),
                (0xab47, 'r'), (0xab48, 'rr'),
                (0xab49, 'r'), (0xab4a, 'rr'),
                (0xab4b, 'r'), (0xab4c, 'r'),
                (0xab4d, 'sh'), (0xab4e, 'u'),
                (0xab4f, 'u'), (0xab50, 'ui'),
                (0xab51, 'ui'), (0xab52, 'u'),
                (0xab53, 'x'), (0xab54, 'x'),
                (0xab55, 'x'), (0xab56, 'x'),
                (0xab57, 'x'), (0xab58, 'x'),
                (0xab59, 'x'), (0xab5a, 'y'),
                (0xab5c, 'h'), (0xab5d, 'l'),
                (0xab5e, 'l'), (0xab5f, 'u'),
                (0xab60, 'e'), (0xab61, 'e'),
                (0xab62, 'oe'), (0xab63, 'uo'),
                (0xab64, 'a'), (0xab65, 'o'),
                (0xab66, 'dz'), (0xab67, 'ts'),
                (0xab68, 'r'), (0xab69, 'w') ]:
    _GLYPH_FOLD[_cp] = _v
_GLYPH_FOLD[0xfdfd] = 'بسم الله الرحمن الرحيم'
_GLYPH_FOLD[0xfdfe] = 'سبحانه وتعالى'
_GLYPH_FOLD[0xfdff] = 'عز وجل'

# Decimal digits (Nd) of every other script fold to
# ASCII like the trainer (ui0707d26; corpus 0x
# non-fa/ar/ascii Nd): the glyph spelling keyed
# apart from the ASCII spelling. Ranges are the
# Unicode Nd blocks (digit = offset mod 10).
for _lo, _hi in [
        (0x07c0, 0x07c9), (0x0966, 0x096f),
        (0x09e6, 0x09ef), (0x0a66, 0x0a6f),
        (0x0ae6, 0x0aef), (0x0b66, 0x0b6f),
        (0x0be6, 0x0bef), (0x0c66, 0x0c6f),
        (0x0ce6, 0x0cef), (0x0d66, 0x0d6f),
        (0x0de6, 0x0def), (0x0e50, 0x0e59),
        (0x0ed0, 0x0ed9), (0x0f20, 0x0f29),
        (0x1040, 0x1049), (0x1090, 0x1099),
        (0x17e0, 0x17e9), (0x1810, 0x1819),
        (0x1946, 0x194f), (0x19d0, 0x19d9),
        (0x1a80, 0x1a89), (0x1a90, 0x1a99),
        (0x1b50, 0x1b59), (0x1bb0, 0x1bb9),
        (0x1c40, 0x1c49), (0x1c50, 0x1c59),
        (0xa620, 0xa629), (0xa8d0, 0xa8d9),
        # Combining Devanagari/Grantha digits are
        # Mn, not Nd (ui0107d27; corpus 0x): the
        # Nd ranges missed them and norm dropped
        # them whole like the trainer.
        (0xa8e0, 0xa8e9), (0x11366, 0x1136c),
        (0xa900, 0xa909), (0xa9d0, 0xa9d9),
        (0xa9f0, 0xa9f9), (0xaa50, 0xaa59),
        (0xabf0, 0xabf9), (0x104a0, 0x104a9),
        (0x10d30, 0x10d39), (0x11066, 0x1106f),
        (0x110f0, 0x110f9), (0x11136, 0x1113f),
        (0x111d0, 0x111d9), (0x112f0, 0x112f9),
        (0x11450, 0x11459), (0x114d0, 0x114d9),
        (0x11650, 0x11659), (0x116c0, 0x116c9),
        (0x11730, 0x11739), (0x118e0, 0x118e9),
        (0x11950, 0x11959), (0x11c50, 0x11c59),
        (0x11d50, 0x11d59), (0x11da0, 0x11da9),
        (0x11f50, 0x11f59), (0x16a60, 0x16a69),
        (0x16ac0, 0x16ac9), (0x16b50, 0x16b59),
        (0x1d7ce, 0x1d7ff), (0x1e140, 0x1e149),
        (0x1e2f0, 0x1e2f9), (0x1e4f0, 0x1e4f9),
        (0x1e950, 0x1e959), (0x1fbf0, 0x1fbf9)]:
    for _cp in range(_lo, _hi + 1):
        _GLYPH_FOLD[_cp] = str((_cp - _lo) % 10)
# Ethiopic/Tamil/Malayalam numeral glyphs are
# No, not Nd (ui0137d27; corpus 0x): the Nd
# ranges missed them and norm dropped them
# whole like the trainer. Fold each glyph to
# its value like the Rumi/Siyaq numerals.
for _cp in range(0x1369, 0x137d):
    _GLYPH_FOLD[_cp] = str(
        _cp - 0x1368 if _cp <= 0x1371 else
        (_cp - 0x1371) * 10 if _cp <= 0x137a else
        100 if _cp == 0x137b else 10000)
for _lo in (0x0bf0, 0x0d70):
    for _off, _v in enumerate(('10', '100', '1000')):
        _GLYPH_FOLD[_lo + _off] = _v
# Archaic Roman (Nl), negative/double circled
# and black-square circled tens (No) survive
# NFKC (ui0207d27; corpus 0x): norm dropped
# them whole like the trainer. Fold each
# glyph to its value; reversed-C U+2183/2184
# are letters and stay.
for _cp, _v in ((0x2180, '1000'), (0x2181, '5000'),
                (0x2182, '10000'), (0x2185, '6'),
                (0x2186, '50'), (0x2187, '50000'),
                (0x2188, '100000')):
    _GLYPH_FOLD[_cp] = _v
for _cp in range(0x24eb, 0x2500):
    _GLYPH_FOLD[_cp] = str(
        _cp - 0x24eb + 11 if _cp <= 0x24f4 else
        _cp - 0x24f5 + 1 if _cp <= 0x24fe else 0)
for _cp in range(0x3248, 0x3250):
    _GLYPH_FOLD[_cp] = str((_cp - 0x3248 + 1) * 10)
# Aegean/Greek/counting-rod numeral glyphs
# (ui0237d27; corpus 0x): No/Nl surviving
# NFKC, norm dropped them whole like the
# trainer. Fold each glyph to its value;
# weight/measure/unit signs (So) stay.
for _cp in range(0x10107, 0x10134):
    _i = _cp - 0x10107
    _GLYPH_FOLD[_cp] = str(
        (_i % 9 + 1) * 10 ** (_i // 9))
for _off, _v in enumerate((
        '1\u20444', '1\u20442', '1', '5', '50', '500',
        '5000', '50000', '5', '10', '50', '100',
        '500', '1000', '5000', '5', '10', '50',
        '100', '500', '1000', '10000', '50000', '10',
        '1', '1', '1', '2', '2', '2',
        '2', '5', '10', '10', '10', '10',
        '10', '30', '50', '50', '50', '50',
        '100', '300', '500', '500', '500', '500',
        '500', '1000', '5000', '5', '50', '1\u20442',
        '1\u20442', '2\u20443', '3\u20444')):
    _GLYPH_FOLD[0x10140 + _off] = _v
_GLYPH_FOLD[0x1018a] = '0'
_GLYPH_FOLD[0x1018b] = '1\u20444'
for _cp in range(0x1d360, 0x1d369):
    _GLYPH_FOLD[_cp] = str(_cp - 0x1d35f)
for _cp in range(0x1d369, 0x1d372):
    _GLYPH_FOLD[_cp] = str((_cp - 0x1d368) * 10)
for _cp in range(0x1d372, 0x1d377):
    _GLYPH_FOLD[_cp] = str(_cp - 0x1d371)
_GLYPH_FOLD[0x1d377] = '1'
_GLYPH_FOLD[0x1d378] = '5'
# Latin Extended-F modifier letters and
# Extended-G assigned (ui0237d27; corpus
# 0x): NFKC reached only part of F (some
# to G glyphs) and none of G, so they
# keyed apart like the Extended-E class.
# Click/glottal letters stay symbols.
for _cp, _v in [
        (0x10780, 'aa'), (0x10781, ':'), (0x10782, ':'), (0x10783, 'ae'),
        (0x10784, 'b'), (0x10785, 'b'), (0x10787, 'dz'), (0x10788, 'dz'),
        (0x10789, 'dz'), (0x1078a, 'dzh'), (0x1078b, 'd'), (0x1078c, 'd'),
        (0x1078d, 'd'), (0x1078e, 'e'), (0x1078f, 'e'), (0x10790, 'fn'),
        (0x10791, 'o'), (0x10792, 'g'), (0x10793, 'g'), (0x10794, 'g'),
        (0x10795, 'h'), (0x10796, 'h'), (0x10797, 'h'), (0x10798, 'j'),
        (0x10799, 'ls'), (0x1079a, 'lz'), (0x1079b, 'l'), (0x1079c, 'l'),
        (0x1079d, 'l'), (0x1079e, 'l'), (0x1079f, 'l'), (0x107a0, 'y'),
        (0x107a1, 'y'), (0x107a2, 'o'), (0x107a3, 'oe'), (0x107a4, 'o'),
        (0x107a5, 'q'), (0x107a6, 'r'), (0x107a7, 'r'), (0x107a8, 'r'),
        (0x107a9, 'r'), (0x107aa, 'r'), (0x107ab, 'tc'), (0x107ac, 'ts'),
        (0x107ad, 'tsh'), (0x107ae, 't'), (0x107af, 't'), (0x107b0, 'v'),
        (0x107b2, 'y'), (0x107ba, 's'),
        (0x1df00, 'fn'), (0x1df01, 'g'), (0x1df02, 'g'), (0x1df03, 'k'),
        (0x1df04, 'l'), (0x1df05, 'l'), (0x1df06, 'y'), (0x1df07, 'n'),
        (0x1df08, 'r'), (0x1df09, 't'), (0x1df0b, 'sh'), (0x1df0c, 'sh'),
        (0x1df0d, 't'), (0x1df0f, 'c'), (0x1df10, 'k'), (0x1df11, 'l'),
        (0x1df12, 'dzh'), (0x1df13, 'l'), (0x1df14, 'n'), (0x1df15, 'r'),
        (0x1df16, 'r'), (0x1df17, 'tsh'), (0x1df18, 'zh'), (0x1df19, 'dzh'),
        (0x1df1a, 'i'), (0x1df1b, 'o'), (0x1df1c, 'tsh'), (0x1df1d, 'c'),
        (0x1df1e, 's'), (0x1df25, 'd'), (0x1df26, 'l'), (0x1df27, 'n'),
        (0x1df28, 'r'), (0x1df29, 's'), (0x1df2a, 't')]:
    _GLYPH_FOLD[_cp] = _v

# Cuneiform/Coptic/Old Italic/Gothic/Old
# Persian/Kaktovik/Mayan/Mende numeral
# glyphs (ui0307d27; corpus 0x): No/Nl
# surviving NFKC, norm dropped them whole
# like the trainer. Fold each glyph to its
# value; cuneiform punctuation stays.
for _off, _v in enumerate((
        '2', '3', '4', '5', '6', '7', '8', '9',
        '3', '4', '5', '6', '7', '8', '9', '4',
        '5', '6', '7', '8', '9', '1', '2', '3',
        '4', '5', '6', '7', '8', '9', '1', '2',
        '3', '4', '5', '2', '3', '3', '4', '5',
        '6', '7', '8', '9', '1', '2', '3', '3',
        '4', '5', '216000', '432000', '1', '2', '3', '3',
        '4', '5', '3', '3', '4', '4', '4', '4',
        '6', '7', '7', '7', '8', '8', '9', '9',
        '9', '9', '2', '3', '4', '5', '6', '1',
        '2', '3', '4', '4', '5', '5', '2', '3',
        '1', '2', '1⁄3', '2⁄3', '5⁄6', '1⁄3', '2⁄3', '1⁄8',
        '1⁄4', '1⁄6', '1⁄4', '1⁄4', '1⁄2', '1⁄3', '2⁄3', '40',
        '50', '4', '5', '6', '7', '8', '9',)):
    _GLYPH_FOLD[0x12400 + _off] = _v
for _cp in range(0x102e1, 0x102fc):
    _i = _cp - 0x102e1
    _GLYPH_FOLD[_cp] = str(
        (_i % 9 + 1) * 10 ** (_i // 9))
for _off, _v in enumerate(('1', '5', '10', '50')):
    _GLYPH_FOLD[0x10320 + _off] = _v
_GLYPH_FOLD[0x10341] = '90'
_GLYPH_FOLD[0x1034a] = '900'
for _off, _v in enumerate(
        ('1', '2', '10', '20', '100')):
    _GLYPH_FOLD[0x103d1 + _off] = _v
for _cp in range(0x1d2c0, 0x1d2d4):
    _GLYPH_FOLD[_cp] = str(_cp - 0x1d2c0)
for _cp in range(0x1d2e0, 0x1d2f4):
    _GLYPH_FOLD[_cp] = str(_cp - 0x1d2e0)
for _cp in range(0x1e8c7, 0x1e8d0):
    _GLYPH_FOLD[_cp] = str(_cp - 0x1e8c6)

# Aramaic-cluster astral numeral glyphs
# (ui0337d27; corpus 0x): No surviving NFKC,
# norm dropped them whole like the trainer.
# Fold each glyph to its value.
for _off, _v in enumerate(('1', '2', '3', '10', '20', '100', '1000', '10000',)):
    _GLYPH_FOLD[0x10858 + _off] = _v
for _off, _v in enumerate(('1', '2', '3', '4', '5', '10', '20',)):
    _GLYPH_FOLD[0x10879 + _off] = _v
for _off, _v in enumerate(('1', '2', '3', '4', '4', '5', '10', '20', '100',)):
    _GLYPH_FOLD[0x108a7 + _off] = _v
for _off, _v in enumerate(('1', '5', '10', '20', '100',)):
    _GLYPH_FOLD[0x108fb + _off] = _v
for _off, _v in enumerate(('1', '10', '20', '100', '2', '3',)):
    _GLYPH_FOLD[0x10916 + _off] = _v
for _off, _v in enumerate(('1', '2', '3', '4', '10', '20', '100', '1000', '1⁄2',)):
    _GLYPH_FOLD[0x10a40 + _off] = _v
for _off, _v in enumerate(('1', '50',)):
    _GLYPH_FOLD[0x10a7d + _off] = _v
for _off, _v in enumerate(('1', '10', '20',)):
    _GLYPH_FOLD[0x10a9d + _off] = _v
for _off, _v in enumerate(('1', '5', '10', '20', '100',)):
    _GLYPH_FOLD[0x10aeb + _off] = _v
for _off, _v in enumerate(('1', '2', '3', '4', '10', '20', '100', '1000',)):
    _GLYPH_FOLD[0x10b58 + _off] = _v
for _off, _v in enumerate(('1', '2', '3', '4', '10', '20', '100', '1000',)):
    _GLYPH_FOLD[0x10b78 + _off] = _v
for _off, _v in enumerate(('1', '2', '3', '4', '10', '20', '100',)):
    _GLYPH_FOLD[0x10ba9 + _off] = _v
for _off, _v in enumerate(('1', '5', '10', '50', '100', '1000',)):
    _GLYPH_FOLD[0x10cfa + _off] = _v
for _off, _v in enumerate(('1', '2', '3', '4', '5', '10', '20', '30', '100', '1⁄2',)):
    _GLYPH_FOLD[0x10f1d + _off] = _v
for _off, _v in enumerate(('1', '10', '20', '100',)):
    _GLYPH_FOLD[0x10f51 + _off] = _v
for _off, _v in enumerate(('1', '2', '3', '4', '10', '20', '100',)):
    _GLYPH_FOLD[0x10fc5 + _off] = _v

# Meroitic/Brahmi/Sinhala/Ahom astral numeral
# glyphs (ui0407d27; corpus 0x): No surviving
# NFKC, norm dropped them whole like the
# trainer. Fold each glyph to its value.
for _off, _v in enumerate(('11⁄12', '1⁄2',)):
    _GLYPH_FOLD[0x109bc + _off] = _v
for _off, _v in enumerate(('1', '2', '3', '4', '5', '6', '7', '8', '9', '10', '20', '30', '40', '50', '60', '70',)):
    _GLYPH_FOLD[0x109c0 + _off] = _v
for _off, _v in enumerate(('100', '200', '300', '400', '500', '600', '700', '800', '900', '1000', '2000', '3000', '4000', '5000', '6000', '7000', '8000', '9000', '10000', '20000', '30000', '40000', '50000', '60000', '70000', '80000', '90000', '100000', '200000', '300000', '400000', '500000', '600000', '700000', '800000', '900000',)):
    _GLYPH_FOLD[0x109d2 + _off] = _v
for _off, _v in enumerate(('1⁄12', '2⁄12', '3⁄12', '4⁄12', '5⁄12', '6⁄12', '7⁄12', '8⁄12', '9⁄12', '10⁄12',)):
    _GLYPH_FOLD[0x109f6 + _off] = _v
for _off, _v in enumerate(('1', '2', '3', '4', '5', '6', '7', '8', '9', '10', '20', '30', '40', '50', '60', '70', '80', '90', '100', '1000',)):
    _GLYPH_FOLD[0x11052 + _off] = _v
for _off, _v in enumerate(('1', '2', '3', '4', '5', '6', '7', '8', '9', '10', '20', '30', '40', '50', '60', '70', '80', '90', '100', '1000',)):
    _GLYPH_FOLD[0x111e1 + _off] = _v
for _off, _v in enumerate(('10', '20',)):
    _GLYPH_FOLD[0x1173a + _off] = _v

# Warang/Bhaiksuki/Tamil/Pahawh/Medefaidrin/
# dingbat astral numeral glyphs (ui0437d27;
# corpus 0x): the last 92 astral No, norm
# dropped them whole like the trainer. Fold
# each glyph to its value (dingbat comma/
# full-stop keep their punctuation).
for _off, _v in enumerate(('10', '20', '30', '40', '50', '60', '70', '80', '90',)):
    _GLYPH_FOLD[0x118ea + _off] = _v
for _off, _v in enumerate(('1', '2', '3', '4', '5', '6', '7', '8', '9', '10', '20', '30', '40', '50', '60', '70', '80', '90', '100',)):
    _GLYPH_FOLD[0x11c5a + _off] = _v
for _off, _v in enumerate(('1⁄320', '1⁄160', '1⁄80', '1⁄64', '1⁄40', '1⁄32', '3⁄80', '3⁄64', '1⁄20', '1⁄16', '1⁄16', '1⁄10', '1⁄8', '3⁄20', '3⁄16', '1⁄5', '1⁄4', '1⁄2', '1⁄2', '3⁄4', '1⁄320',)):
    _GLYPH_FOLD[0x11fc0 + _off] = _v
for _off, _v in enumerate(('10', '100', '10000', '1000000', '100000000', '10000000000', '1000000000000',)):
    _GLYPH_FOLD[0x16b5b + _off] = _v
for _off, _v in enumerate(('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '10', '11', '12', '13', '14', '15', '16', '17', '18', '19', '1', '2', '3',)):
    _GLYPH_FOLD[0x16e80 + _off] = _v
for _off, _v in enumerate(('0.', '0,', '1,', '2,', '3,', '4,', '5,', '6,', '7,', '8,', '9,', '0', '0',)):
    _GLYPH_FOLD[0x1f100 + _off] = _v


# Last BMP numeral glyphs (ui0507d27;
# corpus 0x): Bengali/Oriya/Telugu/
# Malayalam/Tibetan/Khmer/Tai Lue/dingbat/
# Coptic/ideographic/North Indic/Runic/
# Hangzhou/Bamum (140 No/Nl) surviving
# NFKC, norm dropped them whole like the
# trainer. Fold each glyph to its value;
# after this no No/Nl remains unfolded.
for _off, _v in enumerate(('1⁄16', '1⁄8', '3⁄16', '1⁄4', '3⁄4', '16',)):
    _GLYPH_FOLD[0x09f4 + _off] = _v
for _off, _v in enumerate(('1⁄4', '1⁄2', '3⁄4', '1⁄16', '1⁄8', '3⁄16',)):
    _GLYPH_FOLD[0x0b72 + _off] = _v
for _off, _v in enumerate(('0', '1', '2', '3', '1', '2', '3',)):
    _GLYPH_FOLD[0x0c78 + _off] = _v
for _off, _v in enumerate(('1⁄160', '1⁄40', '3⁄80', '1⁄20', '1⁄10', '3⁄20', '1⁄5',)):
    _GLYPH_FOLD[0x0d58 + _off] = _v
for _off, _v in enumerate(('1⁄4', '1⁄2', '3⁄4', '1⁄16', '1⁄8', '3⁄16',)):
    _GLYPH_FOLD[0x0d73 + _off] = _v
for _off, _v in enumerate(('1⁄2', '3⁄2', '5⁄2', '7⁄2', '9⁄2', '11⁄2', '13⁄2', '15⁄2', '17⁄2', '-1⁄2',)):
    _GLYPH_FOLD[0x0f2a + _off] = _v
for _off, _v in enumerate(('0', '1', '2', '3', '4', '5', '6', '7', '8', '9',)):
    _GLYPH_FOLD[0x17f0 + _off] = _v
_GLYPH_FOLD[0x19da] = '1'
for _off, _v in enumerate(('1', '2', '3', '4', '5', '6', '7', '8', '9', '10', '1', '2', '3', '4', '5', '6', '7', '8', '9', '10', '1', '2', '3', '4', '5', '6', '7', '8', '9', '10',)):
    _GLYPH_FOLD[0x2776 + _off] = _v
_GLYPH_FOLD[0x2cfd] = '1⁄2'
for _off, _v in enumerate(('1', '2', '3', '4',)):
    _GLYPH_FOLD[0x3192 + _off] = _v
for _off, _v in enumerate(('1', '2', '3', '4', '5', '6', '7', '8', '9', '10',)):
    _GLYPH_FOLD[0x3220 + _off] = _v
for _off, _v in enumerate(('1', '2', '3', '4', '5', '6', '7', '8', '9', '10',)):
    _GLYPH_FOLD[0x3280 + _off] = _v
for _off, _v in enumerate(('1⁄4', '1⁄2', '3⁄4', '1⁄16', '1⁄8', '3⁄16',)):
    _GLYPH_FOLD[0xa830 + _off] = _v
for _off, _v in enumerate(('17', '18', '19',)):
    _GLYPH_FOLD[0x16ee + _off] = _v
_GLYPH_FOLD[0x3007] = '0'
for _off, _v in enumerate(('1', '2', '3', '4', '5', '6', '7', '8', '9',)):
    _GLYPH_FOLD[0x3021 + _off] = _v
for _off, _v in enumerate(('10', '20', '30',)):
    _GLYPH_FOLD[0x3038 + _off] = _v
for _off, _v in enumerate(('1', '2', '3', '4', '5', '6', '7', '8', '9', '0',)):
    _GLYPH_FOLD[0xa6e6 + _off] = _v

# Negative circled/squared Latin and squared
# word abbreviations (ui0537d27; corpus 0x):
# 67 So glyphs surviving NFKC, norm dropped
# them whole like the trainer. Fold each to
# its letters (U+1F190 squared DJ already
# folds in NFKC, not added).
for _off in range(26):
    _GLYPH_FOLD[0x1f150 + _off] = chr(65 + _off)
    _GLYPH_FOLD[0x1f170 + _off] = chr(65 + _off)
for _off, _v in enumerate(('IC', 'PA', 'SA', 'AB', 'WC', 'CL', 'COOL', 'FREE', 'ID', 'NEW', 'NG', 'OK', 'SOS', 'UP', 'VS',)):
    _GLYPH_FOLD[0x1f18b + _off + (1 if _off >= 5 else 0)] = _v

# Regional-indicator Latin A-Z and letterlike
# survivors (ui0607d27; corpus 0x): 26+16 glyphs
# surviving NFKC, norm dropped them whole like
# the trainer (turned F kept distinct). Fold
# each to its letters.
for _off in range(26):
    _GLYPH_FOLD[0x1f1e6 + _off] = chr(65 + _off)
for _cp, _v in ((0x2114, 'lb'), (0x2117, 'p'), (0x2118, 'P'),
                (0x211e, 'Rx'), (0x211f, 'R'), (0x2123, 'V'),
                (0x2125, 'oz'), (0x2129, 'i'), (0x212e, 'e'),
                (0x2132, 'F'), (0x213a, 'Q'), (0x2141, 'G'),
                (0x2142, 'L'), (0x2143, 'L'), (0x2144, 'Y'),
                (0x214e, 'f')):
    _GLYPH_FOLD[_cp] = _v

# Circled CC (ui0707d27; corpus 0x):
# U+1F16D folds to its clear text CC like
# the trainer; circled C-backslash/human,
# crossed squared P and mask-work stay
# symbols (ambiguous, no fold entry).
_GLYPH_FOLD[0x1f16d] = 'CC'

# Squared letters (ui0637d27; corpus 0x):
# 17 of 18 So glyphs surviving NFKC fold to
# their text like the trainer; second-screen
# has no letter spelling and stays a symbol.
for _cp, _v in ((0x1f19b, '3D'), (0x1f19d, '2K'),
                (0x1f19e, '4K'), (0x1f19f, '8K'),
                (0x1f1a0, '5.1'), (0x1f1a1, '7.1'),
                (0x1f1a2, '22.2'), (0x1f1a3, '60P'),
                (0x1f1a4, '120P'), (0x1f1a5, 'd'),
                (0x1f1a6, 'HC'), (0x1f1a7, 'HDR'),
                (0x1f1a8, 'HI-RES'),
                (0x1f1a9, 'LOSSLESS'),
                (0x1f1aa, 'SHV'), (0x1f1ab, 'UHD'),
                (0x1f1ac, 'VOD')):
    _GLYPH_FOLD[_cp] = _v

def norm(text):
    """Normalized prompt key: fold Arabic-script variants, ZWNJ,
    diacritics, case and punctuation so near-duplicates collide."""
    # Presentation vowel forms U+FC5E-U+FC63 +
    # U+FE70-U+FE7F strip-join like the trainer:
    # NFKC decomposes the isolated forms to
    # SPACE + vowel mark, splitting the dedupe
    # key (ui0607d26; corpus 0x).
    t = str(text or '').translate(
        {cp: None for cp in
         list(range(0xfc5e, 0xfc64))
         + list(range(0xfe70, 0xfe80))})
    t = t.translate(_GLYPH_FOLD)
    t = unicodedata.normalize('NFKC', t)
    # Invisible format chars (FEFF/SHY/word-joiner/RLM/
    # LRM/ALM) inside a word split the dedupe key
    # ('hel<FEFF>lo' vs 'hello'), so a near-duplicate
    # prompt was stored as a distinct record.
    # Same class one step wider: ZWSP/CGJ/MVS, invisible
    # operators and variation selectors/tag chars inside
    # a word split the key the same way.
    t = t.translate({ord(c): None for c in
                     '\ufeff\u00ad\u2060\u200e\u200f\u061c'
                     '\u200b\u034f\u180e'
                     # Ayah markers strip-join like the
                     # trainer, never split (ui0137d26).
                     '\u06dd\u06de\u08e2'}
                    | {cp: None for cp in
                       list(range(0x2061, 0x2065))
                       + list(range(0xfe00, 0xfe10))
                       + [0xe0001]
                       + list(range(0xe0020, 0xe0080))
                       + list(range(0xe0100, 0xe01f0))})
    # Arabic Supplement U+0750-U+077F + Extended-B
    # letter folds and tatweel/dot/tail/Cf/Quranic
    # mark strips like the trainer (ui0507d26;
    # corpus 0x both ranges; base letter verified
    # from each Unicode name, peh/tcheh/gaf/tteh
    # keep their own Persian base).
    t = t.translate(
        {cp: '\u0628' for cp in range(0x0750, 0x0757)}
        | {cp: '\u0628' for cp in (0x08a0, 0x08a1, 0x08b6)}
        | {cp: '\u062a' for cp in (0x08b8, 0x08bf)}
        | {cp: '\u062c' for cp in (0x08a2, 0x08c5, 0x08c6)}
        | {cp: '\u062d' for cp in (0x0757, 0x0758, 0x076e,
                                   0x076f, 0x0772, 0x077c,
                                   0x088a)}
        | {cp: '\u062f' for cp in (0x0759, 0x075a, 0x08ae)}
        | {cp: '\u0631' for cp in (0x075b, 0x076b, 0x076c,
                                   0x0771, 0x08aa, 0x08b9)}
        | {0x08b2: '\u0632', 0x08af: '\u0635',
           0x08c3: '\u063a', 0x08c0: '\u0679',
           0x08c1: '\u0686'}
        | {cp: '\u0633' for cp in (0x075c, 0x076d, 0x0770,
                                   0x077d, 0x077e)}
        | {cp: '\u0637' for cp in (0x088b, 0x088c, 0x08a3)}
        | {cp: '\u0639' for cp in (0x075d, 0x075e, 0x075f,
                                   0x08b3)}
        | {cp: '\u0641' for cp in (0x0760, 0x0761, 0x08a4,
                                   0x08bb)}
        | {cp: '\u0642' for cp in (0x08a5, 0x08b5, 0x08bc,
                                   0x08c4)}
        | {cp: '\u0644' for cp in (0x076a, 0x08a6, 0x08c7)}
        | {cp: '\u0645' for cp in (0x0765, 0x0766, 0x08a7)}
        | {cp: '\u0646' for cp in (0x0767, 0x0768, 0x0769,
                                   0x0889, 0x08bd)}
        | {cp: '\u0648' for cp in (0x0778, 0x0779, 0x08ab,
                                   0x08b1)}
        | {cp: '\u0627' for cp in range(0x0870, 0x0883)}
        | {cp: '\u0627' for cp in (0x0773, 0x0774, 0x08ad)}
        | {cp: '\u06a9' for cp in (0x0762, 0x0763, 0x0764,
                                   0x077f, 0x088d, 0x08b4,
                                   0x08c2)}
        | {cp: '\u06af' for cp in (0x08b0, 0x08c8)}
        | {cp: '\u067e' for cp in (0x08b7, 0x08be)}
        | {cp: '\u06cc' for cp in (0x0775, 0x0776, 0x0777,
                                   0x077a, 0x077b, 0x0886,
                                   0x08a8, 0x08a9, 0x08ac,
                                   0x08ba)}
        | {cp: None for cp in
           list(range(0x0883, 0x0886))
           + [0x0887, 0x0888, 0x088e, 0x0890, 0x0891]
           + list(range(0x0898, 0x08a0))
           # Extended-C marks + presentation symbol/
           # tail strip-join like the trainer
           # (ui0537d26; corpus 0x).
           + list(range(0x10efd, 0x10f00))
           + list(range(0xfbb2, 0xfbc3)) + [0xfe73]})
    t = (t.replace('ي', 'ی').replace('ى', 'ی').replace('ك', 'ک')
          .replace('ة', 'ه').replace('‌', ' '))
    # Hamza-alef / waw / yeh variants and digit scripts:
    # 'أحمد ۱۲۳' vs 'احمد 123' vs 'احمد ١٢٣' are the same
    # prompt typed on different keyboards, but normalized
    # to three dedupe keys and all three were stored.
    t = (t.replace('أ', 'ا').replace('إ', 'ا').replace('آ', 'ا')
          .replace('ٱ', 'ا').replace('ؤ', 'و').replace('ئ', 'ی')
          # Heh-hamza/heh-do/bari-ye/alef-wavy and dotted
          # I (trainer folds them too): the same prompt in
          # those spellings stored as a distinct record.
          .replace('ۀ', 'ه').replace('ھ', 'ه')
          .replace('ے', 'ی').replace('ٲ', 'ا')
          # Heh-goal/yeh-family/kaf-family/small
          # waw-yeh folds like the trainer (ui0137d26).
          .replace('\u06c1', 'ه').replace('\u06c2', 'ه')
          .replace('\u06c3', 'ه').replace('\u06d3', 'ی')
          .replace('\u06cd', 'ی').replace('\u06ce', 'ی')
          .replace('\u06d0', 'ی').replace('\u06e6', 'ی')
          .replace('\u06aa', 'ک').replace('\u06ab', 'ک')
          .replace('\u06e5', 'و')
          # High-hamza family like the trainer
          # (ui0307d26).
          .replace('\u0675', 'ا').replace('\u0676', 'و')
          .replace('\u06c4', 'و').replace('\u0677', 'ی')
          .replace('\u0678', 'ی')
          .replace('\u06c7', 'ی')
          # Waw-variant letters + ae like the trainer
          # (ui0407d26).
          .replace('\u06c5', 'و').replace('\u06c6', 'و')
          .replace('\u06c8', 'و').replace('\u06c9', 'و')
          .replace('\u06ca', 'و').replace('\u06cb', 'و')
          .replace('\u06cf', 'و').replace('\u06d5', 'ه')
          # Kashmiri/Farsi-yeh, keheh, dotless beh/qaf,
          # dal/reh/sheen/dad/ghain/heh dot variants
          # and small Farsi yeh like the trainer
          # (ui0437d26).
          .replace('\u0620', 'ی').replace('\u063d', 'ی')
          .replace('\u063e', 'ی').replace('\u063f', 'ی')
          .replace('\u06d1', 'ی').replace('\u08c9', 'ی')
          .replace('\u063b', 'ک').replace('\u063c', 'ک')
          .replace('\u066e', 'ب').replace('\u066f', 'ق')
          .replace('\u06ee', 'د').replace('\u06ef', 'ر')
          .replace('\u06fa', 'ش').replace('\u06fb', 'ض')
          .replace('\u06fc', 'غ').replace('\u06ff', 'ه')
          .replace('ٳ', 'ا').replace('İ', 'i')
          .translate(str.maketrans(
              '۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩', '01234567890123456789')))
    t = ''.join(c for c in t
                if not ('ً' <= c <= 'ٟ' or c in 'ٰـ'
                        or 'ٴ' == c
                        or 'ۖ' <= c <= 'ۜ'
                        or '۟' <= c <= 'ۤ'
                        or c in 'ۧۨ'
                        or '۪' <= c <= 'ۭ'
                        # Sajdah/Arabic-sign/Extended-A
                        # marks strip like the trainer,
                        # never split (ui0407d26).
                        or c == '\u06e9'
                        or '\u0610' <= c <= '\u061a'
                        # Number signs + Extended-A marks
                        # below the old 08d3 floor
                        # (ui0437d26).
                        or '\u0600' <= c <= '\u0605'
                        or '\u08ca' <= c <= '\u08ff'))
    return ' '.join(re.findall(r'[^\W_]+', t.casefold(), flags=re.UNICODE))

def canonical_kind(kind):
    """Kind drift the collector emits (case, hyphens, spaces:
    'Pivot-Table', 'pivot table') canonicalizes to the
    snake_case form route()/the corpus use; without it such
    a record validated, then route() returned None and it
    was skipped as unknown-kind although a rule covers it."""
    # Collapse every separator run (incl. existing
    # underscores/dots/slashes): 'pivot__table' and
    # 'pivot.table' stored a non-canonical kind before.
    return re.sub(r'[\s\-_./]+', '_',
                  str(kind or '').strip().casefold()).strip('_')

def validate(r):
    if not isinstance(r, dict):
        return 'not-an-object'
    for field, cap in REQUIRED.items():
        v = r.get(field)
        if not isinstance(v, str) or not v.strip():
            return f'missing-{field}'
        if len(v) > cap:
            return f'oversized-{field}'
    # Control / bidi-override characters are schema
    # drift or spoofing (U+202E reverses displayed
    # prompt text); ZWNJ/ZWJ stay legal Persian.
    for field in REQUIRED:
        if any((ord(c) < 32 and c not in '\t\n')
                or 0x7f <= ord(c) <= 0x9f
                or '\u202a' <= c <= '\u202e'
                or '\u2066' <= c <= '\u2069'
                # A lone surrogate (JSON "\ud800") passed
                # validation, then crashed the atomic
                # write's UTF-8 encode -- the whole ingest
                # died on one corrupt record.
                or '\ud800' <= c <= '\udfff'
                # U+2028/U+2029: splitlines() readers split
                # the written record in half and the NEXT
                # ingest died parsing its own corpus.
                or c in '\u2028\u2029'
                for c in r[field]):
            return f'bad-chars-{field}'
    # A secret pasted into the taught text itself
    # (answer/guidance/name) was stored verbatim into
    # the embedded corpus: only the source URL was
    # scanned. High-confidence key shapes only, so
    # teaching prose about passwords still passes.
    # version_gate is stored too but was never scanned.
    secret_fields = [f for f in REQUIRED if f != 'source']
    if isinstance(r.get('version_gate'), str):
        secret_fields.append('version_gate')
    for field in secret_fields:
        if re.search(r'sk-(?:proj-)?[A-Za-z0-9_-]{16,}'
                     r'|gh[pousr]_[A-Za-z0-9]{20,}'
                     r'|github_pat_[A-Za-z0-9_]{20,}'
                     r'|AKIA[0-9A-Z]{16}'
                     r'|xox[baprs]-[A-Za-z0-9-]{10,}'
                     r'|AIza[0-9A-Za-z_-]{35}'
                     r'|-----BEGIN [A-Z ]*PRIVATE KEY'
                     r'(?: BLOCK)?-----'  # PGP armor (ui0807d27)
                     r'|(?i:bearer)\s+[A-Za-z0-9._~+/-]{16,}={0,2}'
                     # JWT, Stripe sk_live/rk_live, GitLab, npm,
                     # Hugging Face and Google OAuth token
                     # shapes, plus a quoted credential
                     # assignment, stored verbatim before.
                     r'|eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}'
                     r'\.[A-Za-z0-9_-]{8,}'
                     r'|(?:sk|rk)_(?:live|test)_[A-Za-z0-9]{16,}'
                     r'|glpat-[A-Za-z0-9_-]{20,}'
                     r'|npm_[A-Za-z0-9]{30,}'
                     r'|hf_[A-Za-z0-9]{30,}'
                     r'|ya29\.[A-Za-z0-9_-]{20,}'
                     # xAI/PyPI/DigitalOcean/Shopify/AWS
                     # session token shapes (ui0107d26).
                     r'|xai-[A-Za-z0-9]{20,}'
                     r'|pypi-[A-Za-z0-9_-]{16,}'
                     r'|dop_v1_[A-Za-z0-9]{32,}'
                     r'|shp(?:at|ca|pa|ss)_[A-Za-z0-9]{32,}'
                     # Groq/Replicate/Tavily/Linear/Notion/
                     # Supabase/Slack-app/Figma/Resend and
                     # Telegram-bot/Twilio shapes (ui0137d26;
                     # only shpat was named before).
                     r'|gsk_[A-Za-z0-9]{20,}|r8_[A-Za-z0-9]{20,}'
                     r'|tvly-[A-Za-z0-9_-]{16,}'
                     r'|lin_api_[A-Za-z0-9]{20,}'
                     r'|ntn_[A-Za-z0-9]{20,}|sbp_[A-Za-z0-9]{20,}'
                     r'|xapp-[A-Za-z0-9-]{16,}'
                     r'|figd_[A-Za-z0-9_-]{20,}'
                     r'|re_[A-Za-z0-9]{24,}'
                     # Fireworks/Voyage/Jina/LangSmith/
                     # Pinecone/PlanetScale/Doppler/Vault/
                     # Grafana/Sentry/PostHog/Razorpay/
                     # Square/Docker/Mailgun shapes stored
                     # verbatim (ui0307d26).
                     r'|fw_[A-Za-z0-9]{24,}|pa-[A-Za-z0-9_-]{24,}'
                     r'|jina_[A-Za-z0-9]{24,}'
                     r'|lsv2_[A-Za-z0-9_-]{16,}'
                     r'|pcsk_[A-Za-z0-9_-]{20,}'
                     r'|pscale_(?:tkn|pw|oauth)_[A-Za-z0-9_-]{16,}'
                     r'|dp\.(?:st|pt|sa|scim)\.[A-Za-z0-9_-]{16,}'
                     r'|hvs\.[A-Za-z0-9_-]{16,}'
                     r'|glsa_[A-Za-z0-9_-]{20,}'
                     r'|sntrys_[A-Za-z0-9_-]{20,}'
                     r'|phx_[A-Za-z0-9]{24,}'
                     r'|rzp_(?:live|test)_[A-Za-z0-9]{10,}'
                     r'|sq0atp-[A-Za-z0-9_-]{16,}'
                     r'|dckr_pat_[A-Za-z0-9_-]{20,}'
                     r'|\bkey-[0-9a-f]{32}\b'
                     # Cartesia/RunPod/Neon/Render/Netlify/
                     # Cloudflare/Fly/GitLab/Atlassian/
                     # Bitbucket/Airtable/HubSpot/NewRelic/
                     # Axiom/Honeycomb/PubNub/Linear/Discord
                     # shapes stored verbatim (ui0407d26).
                     r'|sk_car_[A-Za-z0-9_-]{16,}'
                     r'|rpa_[A-Za-z0-9_-]{16,}'
                     r'|npg_[A-Za-z0-9]{12,}'
                     r'|rnd_[A-Za-z0-9_-]{16,}'
                     r'|nfp_[A-Za-z0-9_-]{16,}'
                     r'|cf(?:ut|at)_[A-Za-z0-9_-]{24,}'
                     # NVIDIA nvapi-, Vercel vcp_
                     # and Cloudflare global cfk_/
                     # Wrangler cfoat_ shapes
                     # (ui0307d27) slipped the
                     # generic gate at probed
                     # lengths (SendGrid SG. was
                     # already caught generically).
                     r'|nvapi-[A-Za-z0-9_-]{24,}'
                     r'|vcp_[A-Za-z0-9_-]{16,}'
                     r'|cf(?:k|oat)_[A-Za-z0-9_-]{24,}'
                     # Adafruit aio_, Branch
                     # secret_live_/secret_test_,
                     # Clojars CLOJARS_ and Ionic
                     # ion_ shapes (ui0337d27)
                     # slipped the generic gate at
                     # probed lengths (Branch
                     # key_live_ is the public app
                     # key, not added).
                     r'|aio_[A-Za-z0-9]{20,}'
                     r'|secret_(?:live|test)_'
                     r'[A-Za-z0-9]{20,}'
                     r'|(?i:clojars_)[A-Za-z0-9]{20,}'
                     r'|ion_[A-Za-z0-9_-]{20,}'
                     # Fastmail fmu1-, Honeybadger
                     # hbp_, Retool retool_ak_ and
                     # Wix IST. shapes (ui0407d27)
                     # slipped the generic gate at
                     # probed lengths (Circle
                     # TEST_API_KEY:/Mercury
                     # secret-token: already caught
                     # generically, not added).
                     r'|fmu1-[A-Za-z0-9_-]{20,}'
                     r'|hbp_[A-Za-z0-9_-]{20,}'
                     r'|retool_ak_[A-Za-z0-9_-]{16,}'
                     r'|IST\.[A-Za-z0-9_-]{20,}'
                     # sktsec_/pat./v2x/rc_/cpk_/
                     # pl_/tly- shapes (ui0437d27)
                     # slipped the generic gate at
                     # probed lengths.
                     r'|sktsec_[A-Za-z0-9_-]{16,}'
                     r'|pat\.[A-Za-z0-9_-]{20,}'
                     r'|v2x[A-Za-z0-9_-]{20,}'
                     r'|rc_[A-Za-z0-9_-]{20,}'
                     r'|cpk_[A-Za-z0-9_-]{20,}'
                     r'|pl_[A-Za-z0-9_-]{20,}'
                     r'|tly-[A-Za-z0-9_-]{20,}'
                     # Sendbird/Mapbox-secret/Lob
                     # shapes (ui0507d27) slipped
                     # the generic gate at probed
                     # lengths (pk.eyJ is the public
                     # Mapbox token and passes;
                     # Lob live_/test_ hex40 slipped
                     # the digit+uppercase gate).
                     r'|Sendbird[A-Za-z0-9+/=]{20,}'
                     r'|sk\.eyJ[A-Za-z0-9_-]{10,}'
                     r'\.[A-Za-z0-9_-]{10,}'
                     r'|\b(?:live|test)_[0-9a-f]{40}\b'
                     # Missive/Plane/LiveChat shapes
                     # (ui0537d27) slipped the
                     # generic gate at probed
                     # lengths (short slugs pass).
                     r'|missive_pat-[A-Za-z0-9_-]{20,}'
                     r'|plane_api_[A-Za-z0-9_-]{20,}'
                     r'|\bdal:[A-Za-z0-9_-]{20,}'
                     # Flagsmith ser./GrowthBook
                     # secret_/Kit kit_ shapes
                     # (ui0607d27) slipped the
                     # generic gate at probed
                     # lengths (kit_ at every
                     # probed length; short slugs
                     # pass, corpus 0 FP).
                     r'|\bser\.[A-Za-z0-9]{20,}'
                     r'|secret_[A-Za-z0-9]{20,}'
                     r'|kit_[A-Za-z0-9]{20,}'
                     # Backblaze K00 application-key
                     # shape (ui0637d27) slipped the
                     # generic gate at 31 chars
                     # (short K00 slugs pass, corpus
                     # 0 FP).
                     r'|\bK00[A-Za-z0-9+/]{28}\b'
                     # Captcha shapes (ui0737d27):
                     # reCAPTCHA 6L..40 and Turnstile
                     # 0x4AAAAAAA.. site/secret share
                     # one shape, so exact-shape
                     # conservative gate (public key
                     # rejected too, harmless; short
                     # slugs pass, corpus 0 FP).
                     # hCaptcha secret is 0x+40hex;
                     # its UUID sitekey passes.
                     r'|\b6L[0-9A-Za-z_-]{38}\b'
                     r'|\b0x4AAAAAAA[0-9A-Za-z_-]{16,}\b'
                     r'|\b0x[0-9a-fA-F]{40}\b'
                     r'|f[om]1_[A-Za-z0-9_-]{16,}'
                     r'|gl(?:dt|soat|rt)-[A-Za-z0-9_-]{16,}'
                     r'|ATATT3xFfGF0[A-Za-z0-9_-]{16,}'
                     r'|ATBB[A-Za-z0-9_-]{20,}'
                     r'|pat[A-Za-z0-9]{14}\.[0-9a-f]{64}'
                     r'|pat-(?:na|eu)\d-[0-9a-f-]{20,}'
                     r'|NRAK-[A-Za-z0-9]{20,}'
                     r'|xaat-[A-Za-z0-9_-]{16,}'
                     r'|hcaik_[A-Za-z0-9_-]{16,}'
                     r'|sec-c-[0-9a-f-]{20,}'
                     r'|lin_oauth_[A-Za-z0-9_-]{16,}'
                     r'|\b[MN][A-Za-z0-9_-]{23,}\.'
                     r'[A-Za-z0-9_-]{6}\.[A-Za-z0-9_-]{27,}'
                     r'|\b\d{8,10}:AA[A-Za-z0-9_-]{30,}'
                     # Perplexity/Stripe-webhook/Google/
                     # Supabase/Brevo/Heroku/Alibaba/
                     # Tencent/AWS-prefix/Notion/Facebook/
                     # LaunchDarkly shapes (ui0437d26).
                     r'|pplx-[A-Za-z0-9_-]{16,}'
                     r'|whsec_[A-Za-z0-9]{16,}'
                     r'|GOCSPX-[A-Za-z0-9_-]{16,}'
                     r'|sb_secret_[A-Za-z0-9_-]{16,}'
                     r'|xkeysib-[A-Za-z0-9_-]{16,}'
                     r'|HRKU-[A-Za-z0-9_-]{16,}'
                     r'|LTAI[A-Za-z0-9]{12,}'
                     r'|AKID[A-Za-z0-9]{20,}'
                     r'|(?:ABIA|ACCA|AGPA|AIDA|AIPA|ANPA|'
                     r'ANVA|APKA|AROA|ASCA)[0-9A-Z]{16}'
                     r'|secret_[A-Za-z0-9]{32,}'
                     r'|EAACEdEose0cBA[A-Za-z0-9_-]{16,}'
                     r'|(?:sdk|mob)-[0-9a-f]{8}-[0-9a-f]{4}-'
                     r'[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}'
                     # Databricks/Postman/Contentful/
                     # Langfuse/Deno/Stytch/DigitalOcean
                     # shapes (ui0507d26; sk-lf/sk-helicone/
                     # csk- already ride the sk- shape).
                     r'|dapi[0-9a-f]{32}'
                     r'|PMAK-[0-9a-f-]{20,}'
                     r'|CFPAT-[A-Za-z0-9_-]{20,}'
                     r'|pk-lf-[A-Za-z0-9_-]{16,}'
                     r'|ddp_[A-Za-z0-9_-]{16,}'
                     r'|secret-token-(?:live|test)-'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|do\.o1_[A-Za-z0-9_-]{16,}'
                     r'|\bSK[0-9a-f]{32}\b'
                     # Sonar/Pulumi/Terraform/Statsig/
                     # ClickUp/GitBook/ReadMe/Buildkite/
                     # CircleCI/Vault-batch/Xata/
                     # LaunchDarkly/WorkOS shapes stored
                     # verbatim (ui0537d26).
                     r'|sq[uap]_[A-Za-z0-9_-]{16,}'
                     r'|pul-[A-Za-z0-9_-]{16,}'
                     r'|[A-Za-z0-9_-]+\.atlasv1\.'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|secret-[A-Za-z0-9]{24,}'
                     r'|pk_\d+_[A-Za-z0-9]{16,}'
                     r'|gb_api_[A-Za-z0-9_-]{16,}'
                     r'|rdme_[A-Za-z0-9_-]{16,}'
                     r'|bkua_[A-Za-z0-9_-]{16,}'
                     r'|CCIPAT_[A-Za-z0-9_-]{16,}'
                     r'|hvb\.[A-Za-z0-9_-]{16,}'
                     r'|xau_[A-Za-z0-9_-]{16,}'
                     r'|api-[0-9a-f]{8}-[0-9a-f]{4}-'
                     r'[0-9a-f]{4}-[0-9a-f]{4}-'
                     r'[0-9a-f]{12}'
                     r'|sk_[A-Za-z0-9]{32,}'
                     # Riot/Mailchimp/PayPal/Square/
                     # Liveblocks/OneSignal/FCM/Modal
                     # shapes stored verbatim (ui0607d26;
                     # sk_prod/sk_dev ride no sk_ shape
                     # because of the second underscore;
                     # Modal ak-/as- is digit+uppercase
                     # gated so save-as- slugs pass).
                     r'|RGAPI-[0-9a-f]{8}-[0-9a-f]{4}-'
                     r'[0-9a-f]{4}-[0-9a-f]{4}-'
                     r'[0-9a-f]{12}'
                     r'|\b[0-9a-f]{32}-us\d{1,2}\b'
                     r'|access_token\$(?:production|'
                     r'sandbox)\$[A-Za-z0-9]{8,}\$'
                     r'[A-Za-z0-9]{16,}'
                     r'|EAAA[A-Za-z0-9_-]{20,}'
                     r'|sk_(?:prod|dev)_[A-Za-z0-9_-]{16,}'
                     r'|os_v2_app_[A-Za-z0-9_-]{16,}'
                     r'|AAAA[A-Za-z0-9_-]{20,}:APA91b'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|\ba[ks]-(?=[A-Za-z0-9]{16,})'
                     r'(?=[A-Za-z0-9]*\d)'
                     r'(?=[A-Za-z0-9]*[A-Z])'
                     r'[A-Za-z0-9]{16,}'
                     # Salesforce/Zoho/Asana/Sourcegraph/
                     # Grafana-cloud/Sentry-DSN/PubNub-pub/
                     # Ably/Twitch/Instagram/X-bearer/
                     # WhatsApp-EAA/Roblox/Mem0/Chroma/
                     # Telnyx/Bitbucket-old/Fal shapes
                     # stored verbatim (ui0637d26; Chroma
                     # ck- and Telnyx KEY are digit+upper
                     # gated so slugs pass, Sentry DSN has
                     # no colon so the URL-credential shape
                     # never saw it).
                     r'|\b00D[A-Za-z0-9]{12,}!'
                     r'[A-Za-z0-9._-]{16,}'
                     r'|\b1000\.[A-Za-z0-9_-]{16,}\.'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|\b1/\d{10,}:[0-9a-f]{32}\b'
                     r'|sgp_[A-Za-z0-9_-]{16,}'
                     r'|glc_[A-Za-z0-9_-]{20,}'
                     r'|[0-9a-f]{32}@[a-z0-9.-]*sentry\.io'
                     r'|pub-c-[0-9a-f-]{20,}'
                     r'|\b[A-Za-z0-9_-]{6}\.[A-Za-z0-9_-]{6}'
                     r':[A-Za-z0-9_-]{16,}'
                     r'|oauth:[a-z0-9]{20,}'
                     r'|IGQVJ[A-Za-z0-9_-]{20,}'
                     r'|\bA{8,}[A-Za-z0-9]{16,}%3D'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|EAA[A-Za-z0-9_-]{30,}'
                     r'|WARNING:-DO-NOT-SHARE-THIS'
                     r'|\bm0-[A-Za-z0-9_-]{16,}'
                     r'|\bck-(?=[A-Za-z0-9]{16,})'
                     r'(?=[A-Za-z0-9]*\d)'
                     r'(?=[A-Za-z0-9]*[A-Z])'
                     r'[A-Za-z0-9]{16,}'
                     r'|\bKEY(?=[0-9A-Z]{20,})'
                     r'(?=[0-9A-Z]*\d)[0-9A-Z]{20,}'
                     r'|ATCTT3xFfGN0[A-Za-z0-9_-]{16,}'
                     # Fal secret widened (ui2037d26):
                     # newer fal keys carry a 20-hex
                     # secret after the UUID colon,
                     # not only the older 32-hex form;
                     # bare UUID and short colon-hex
                     # pass, corpus 0 false positives.
                     r'|\b[0-9a-f]{8}-[0-9a-f]{4}-'
                     r'[0-9a-f]{4}-[0-9a-f]{4}-'
                     r'[0-9a-f]{12}:[0-9a-f]{20,}\b'
                     # Okta/1Password/Infisical/Flagsmith/
                     # UptimeRobot/JFrog/Convex/Mandrill/
                     # MessageBird/LiveKit/PubNub-sub/
                     # Zhipu/Anyscale shapes stored
                     # verbatim (ui0707d26; Okta/MessageBird/
                     # Mandrill/LiveKit/Flagsmith are
                     # digit+letter gated so docs slugs
                     # pass).
                     r'|\b00(?=[A-Za-z0-9_-]{40}\b)'
                     r'(?=[A-Za-z0-9_-]*\d)'
                     r'(?=[A-Za-z0-9_-]*[A-Za-z])'
                     r'[A-Za-z0-9_-]{40}\b'
                     r'|ops_eyJ[A-Za-z0-9_-]{16,}'
                     r'|\bst\.[0-9a-f]{8}-[0-9a-f]{4}-'
                     r'[0-9a-f]{4}-[0-9a-f]{4}-'
                     r'[0-9a-f]{12}\.[A-Za-z0-9_-]{16,}'
                     r'|\bser\.(?=[A-Za-z0-9]{32,})'
                     r'(?=[A-Za-z0-9]*\d)'
                     r'(?=[A-Za-z0-9]*[A-Z])'
                     r'[A-Za-z0-9]{32,}'
                     r'|\bu\d{6,}-[0-9a-f]{20,}\b'
                     r'|AKCp[A-Za-z0-9]{20,}'
                     r'|\b(?:prod|dev|preview):'
                     r'[a-z0-9-]+\|eyJ[A-Za-z0-9_-]{16,}'
                     r'|\bmd-(?=[A-Za-z0-9]{20,})'
                     r'(?=[A-Za-z0-9]*\d)'
                     r'(?=[A-Za-z0-9]*[A-Z])'
                     r'[A-Za-z0-9]{20,}'
                     r'|\blive_(?=[A-Za-z0-9]{20,})'
                     r'(?=[A-Za-z0-9]*\d)'
                     r'(?=[A-Za-z0-9]*[A-Z])'
                     r'[A-Za-z0-9]{20,}'
                     r'|\bAPI(?=[A-Za-z0-9]{12}\b)'
                     r'(?=[A-Za-z0-9]*\d)'
                     r'(?=[A-Za-z0-9]*[a-z])'
                     r'(?=[A-Za-z0-9]*[A-Z])'
                     r'[A-Za-z0-9]{12}\b'
                     r'|sub-c-[0-9a-f-]{20,}'
                     r'|\b[0-9a-f]{32}\.[A-Za-z0-9]{16}\b'
                     r'|esecret_[A-Za-z0-9]{16,}'
                     # Square/Slack-config/PostHog/Axiom/
                     # Google-refresh token shapes stored
                     # verbatim (ui0737d26; xoxe.xoxp-
                     # already rode the xox[baprs] shape).
                     r'|sq0csp-[A-Za-z0-9_-]{16,}'
                     r'|xoxe-[A-Za-z0-9-]{10,}'
                     r'|phc_[A-Za-z0-9]{16,}'
                     r'|xapt-[A-Za-z0-9_-]{16,}'
                     r'|\b1//[A-Za-z0-9_-]{20,}'
                     # Paddle/Polar/Zuplo/Vault-recovery/
                     # Volcengine/DeepL-free/Brave/
                     # Octopus/GitLab-agent token shapes
                     # stored verbatim (ui1407d26; Brave
                     # BSA and Octopus API-<26> are
                     # digit+letter gated so slugs pass,
                     # sb_publishable_ is public and
                     # passes).
                     r'|pdl_(?:live|sdbx)_apikey_'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|polar_oat_[A-Za-z0-9_-]{16,}'
                     r'|zpka_[A-Za-z0-9_-]{16,}'
                     r'|hvr\.[A-Za-z0-9_-]{16,}'
                     r'|AKLT[A-Za-z0-9_-]{16,}'
                     r'|[0-9a-f]{8}-[0-9a-f]{4}-'
                     r'[0-9a-f]{4}-[0-9a-f]{4}-'
                     r'[0-9a-f]{12}:fx'
                     r'|\bBSA(?=[A-Za-z0-9_-]{20,})'
                     r'(?=[A-Za-z0-9_-]*\d)'
                     r'(?=[A-Za-z0-9_-]*[A-Za-z])'
                     r'[A-Za-z0-9_-]{20,}'
                     r'|\bAPI-(?=[A-Za-z0-9]{26}\b)'
                     r'(?=[A-Za-z0-9]*\d)'
                     r'(?=[A-Za-z0-9]*[A-Za-z])'
                     r'[A-Za-z0-9]{26}\b'
                     r'|glagent-[A-Za-z0-9_-]{16,}'
                     # Doppler/Trigger.dev/Inngest/Neon/
                     # Together token shapes stored
                     # verbatim (ui1437d26; corpus 0
                     # false positives, sb_publishable_
                     # and pk_prod_ public keys pass).
                     r'|dp\.(?:st|ct|audit|cli)\.'
                     r'[A-Za-z0-9._-]{16,}'
                     r'|tr_(?:prod|dev)_[A-Za-z0-9_-]{16,}'
                     r'|signkey-(?:prod|dev)-'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|napi_[A-Za-z0-9_-]{16,}'
                     r'|tgp_v1_[A-Za-z0-9_-]{16,}'
                     # Appwrite/Brevo-SMTP/GitLab-CI/
                     # Polar/Vercel-AI/dbt/Mintlify/
                     # Trello token shapes stored
                     # verbatim (ui1507d26; standard_
                     # is hex-gated so standard_report
                     # slugs pass, corpus 0 false
                     # positives, sb_publishable_ and
                     # pk_prod_/pk_live_ public pass).
                     # Backlog cu_/rw_/private_ generic
                     # prefixes added only behind a
                     # 24+ digit+uppercase gate: slug
                     # spellings (cu_2026_report) pass.
                     r'|standard_[0-9a-f]{32,}'
                     r'|xsmtpsib-[A-Za-z0-9_-]{16,}'
                     r'|glcbt-[A-Za-z0-9_-]{16,}'
                     r'|polar_pat_[A-Za-z0-9_-]{16,}'
                     r'|vck_[A-Za-z0-9_-]{16,}'
                     r'|dbtc_[A-Za-z0-9_-]{16,}'
                     r'|mint_[A-Za-z0-9_-]{16,}'
                     r'|\bATTA[0-9a-f]{32,}'
                     r'|\b(?:cu|rw|private)_'
                     r'(?=[A-Za-z0-9]{24,})'
                     r'(?=[A-Za-z0-9]*\d)'
                     r'(?=[A-Za-z0-9]*[A-Z])'
                     r'[A-Za-z0-9]{24,}'
                     # Tailscale/age/WakaTime/Apify/
                     # Firecrawl/E2B/Dropbox/Vercel-Blob/
                     # Klaviyo/Ghost/NuGet/RubyGems/GitLab-
                     # OAuth/W&B token shapes stored
                     # verbatim (ui1537d26; fc-/pk_/sl.
                     # are hex/length gated so slugs and
                     # pk_live_/sb_publishable_ public
                     # keys pass, corpus 0 false pos.).
                     r'|tskey-(?:api|client|auth)-'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|AGE-SECRET-KEY-1[0-9A-Z]{50,}'
                     r'|waka_[0-9a-f]{8}-[0-9a-f]{4}-'
                     r'[0-9a-f]{4}-[0-9a-f]{4}-'
                     r'[0-9a-f]{12}'
                     r'|apify_api_[A-Za-z0-9]{20,}'
                     r'|\bfc-[0-9a-f]{32}\b'
                     r'|\be2b_[0-9a-f]{20,}'
                     r'|\bsl\.[A-Za-z0-9_-]{40,}'
                     r'|vercel_blob_rw_[A-Za-z0-9_-]{16,}'
                     r'|\bpk_[0-9a-f]{32}\b'
                     r'|\b[0-9a-f]{24}:[0-9a-f]{64}\b'
                     r'|\boy2[A-Za-z0-9]{40,}'
                     r'|\brubygems[0-9a-f]{40,}'
                     r'|gloas-[A-Za-z0-9_-]{16,}'
                     r'|wandb_v1_[A-Za-z0-9_-]{20,}'
                     # WooCommerce ck_/cs_ hex40, AWS
                     # session FQoGZXIvYXdz, Scaleway
                     # SCWSECRET- and YouTrack perm:
                     # token shapes stored verbatim
                     # (ui1637d26; ck_/cs_ hex-gated so
                     # ck_report/cs_101 slugs and
                     # pk_live_/sb_publishable_ public
                     # keys pass, corpus 0 false pos.).
                     r'|\bc[ks]_[0-9a-f]{40}\b'
                     r'|FQoGZXIvYXdz[A-Za-z0-9+/=_-]{16,}'
                     r'|SCWSECRET-[0-9a-f-]{20,}'
                     r'|perm:[A-Za-z0-9._=-]{16,}'
                     # Backlog (ui1707d26): Courier
                     # pk_prod_/pk_test_ is a server
                     # secret but pk_prod_ is a public
                     # publishable key elsewhere, so
                     # pk_ is context-gated (courier/
                     # hgraph within 40 chars, either
                     # side) and bare pk_prod_/pk_live_
                     # public still passes; dk_prod_/
                     # dk_test_ draft keys have no
                     # public namesake and are gated
                     # bare. Sanity sk+60 alnum has no
                     # dash/underscore so no sk-/sk_
                     # shape saw it (digit+upper+lower
                     # gated, short sk words pass).
                     # Datadog/Bugsnag hex32/40 is
                     # MD5/SHA1-shaped bare, so it is
                     # context-gated the same way and
                     # bare checksums/commits pass.
                     r'|\bdk_(?:prod|test)_'
                     r'(?=[A-Za-z0-9_-]{16,})'
                     r'(?=[A-Za-z0-9_-]*\d)'
                     r'(?=[A-Za-z0-9_-]*[A-Z])'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|(?i:courier|hgraph)[\s\S]{0,40}?'
                     r'(?:pk|dk)_(?:prod|test)_'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|(?:pk|dk)_(?:prod|test)_'
                     r'[A-Za-z0-9_-]{16,}[\s\S]{0,40}?'
                     r'(?i:courier|hgraph)'
                     r'|\bsk(?=[A-Za-z0-9]{60,}\b)'
                     r'(?=[A-Za-z0-9]*\d)'
                     r'(?=[A-Za-z0-9]*[A-Z])'
                     r'(?=[A-Za-z0-9]*[a-z])'
                     r'[A-Za-z0-9]{60,}\b'
                     r'|(?i:datadog|bugsnag|'
                     r'dd[-_]api[-_]key|'
                     r'dd[-_]app(?:lication)?[-_]key)'
                     r'[\s\S]{0,40}?'
                     r'\b[0-9a-f]{32}(?:[0-9a-f]{8})?\b'
                     # Azure SAS / AWS+GCP presigned
                     # signatures in taught text: the
                     # source side already rejected sig=,
                     # the answer side stored it (ui0137d26).
                     r'|(?i:[?&]sig=)'
                     r'(?!(?i:your|example|placeholder|'
                     r'redacted|insert|replace|sample|'
                     r'dummy|xxxx))'
                     r'[A-Za-z0-9%+/=_-]{12,}'
                     r'|(?i:X-Amz-Signature|X-Goog-Signature)'
                     r'\s*=\s*'
                     r'(?!(?i:your|example|placeholder|'
                     r'redacted|insert|replace|sample|'
                     r'dummy|xxxx))'
                     r'[A-Za-z0-9%+/=_-]{16,}'
                     # Turbopuffer/Browserbase/Daytona/
                     # Scrapfly/Roblox-cookie shapes and
                     # password-hash FORMATS stored
                     # verbatim (ui1737d26). Generic
                     # *_hash stays unadded (public
                     # file/commit checksums pass), but
                     # bcrypt/argon2/crypt strings are
                     # credential material by format, so
                     # they are gated wherever they sit;
                     # hex checksums and slugs pass,
                     # corpus 0 false positives.
                     r'|\btpuf_[A-Za-z0-9_-]{16,}'
                     r'|\bbb_live_[A-Za-z0-9_-]{16,}'
                     r'|\bdtn_[A-Za-z0-9_-]{16,}'
                     r'|\bscp-live-[A-Za-z0-9_-]{16,}'
                     r'|_\|WARNING:-DO-NOT-SHARE-THIS'
                     r'|\$2[aby]\$\d{2}\$[./A-Za-z0-9]{40,}'
                     r'|\$argon2(?:id|i|d)\$'
                     r'[A-Za-z0-9+/=$,]{20,}'
                     r'|\$[1567]\$(?:rounds=\d+\$)?'
                     r'[./A-Za-z0-9]{8,}\$'
                     r'[./A-Za-z0-9]{20,}'
                     # Wider password-hash FORMATS +
                     # Flutterwave/Mollie-test/
                     # Checkout-sandbox/MailerSend/
                     # Nomic/mixedbread/Runway shapes
                     # and context-gated bare-hex/
                     # UUID providers (ui1807d26):
                     # yescrypt/apr1/phpBB/Django/
                     # Werkzeug/LDAP-SSHA strings are
                     # credential material by format;
                     # test_/nk-/key_ are length/
                     # digit/hex gated so slugs pass,
                     # deepgram/assemblyai/serper hex
                     # and exa UUID need their provider
                     # name within 40 chars so bare
                     # checksums/UUIDs pass, corpus 0
                     # false positives.
                     r'|\$y\$[./A-Za-z0-9]{1,16}\$'
                     r'[./A-Za-z0-9]{8,}\$'
                     r'[./A-Za-z0-9]{16,}'
                     r'|\$apr1\$[./A-Za-z0-9]{1,8}\$'
                     r'[./A-Za-z0-9]{16,}'
                     r'|\$[PH]\$[./A-Za-z0-9]{24,}'
                     r'|\bpbkdf2_sha256\$\d+\$'
                     r'[^$\s]{1,64}\$[A-Za-z0-9+/=]{16,}'
                     r'|\bpbkdf2:(?:sha1|sha256|sha512)'
                     r'(?::\d+)?\$[^$\s]{1,64}\$'
                     r'[0-9a-f]{32,}'
                     r'|\bscrypt:\d+:\d+:\d+\$'
                     r'[^$\s]{1,64}\$[0-9a-f]{32,}'
                     r'|\b(?:sha1|md5)\$[^$\s]{1,64}\$'
                     r'[0-9a-f]{32,40}\b'
                     r'|\{(?:SSHA|SHA512|SHA256|SHA)\}'
                     r'[A-Za-z0-9+/=]{16,}'
                     r'|\bFLWSECK(?:_TEST)?-'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|\btest_(?=[A-Za-z0-9]{24,})'
                     r'(?=[A-Za-z0-9]*\d)'
                     r'(?=[A-Za-z0-9]*[A-Z])'
                     r'[A-Za-z0-9]{24,}'
                     r'|\bsk_sbox_[A-Za-z0-9_-]{16,}'
                     r'|\bmlsn\.[A-Za-z0-9_-]{16,}'
                     r'|\bnk-(?=[A-Za-z0-9]{20,})'
                     r'(?=[A-Za-z0-9]*\d)'
                     r'(?=[A-Za-z0-9]*[A-Z])'
                     r'[A-Za-z0-9]{20,}'
                     r'|\bmxb_[A-Za-z0-9_-]{16,}'
                     r'|\bkey_[0-9a-f]{40,}\b'
                     r'|(?i:deepgram|assemblyai|serper)'
                     r'[\s\S]{0,40}?\b[0-9a-f]{32}'
                     r'(?:[0-9a-f]{8})?\b'
                     r'|(?i:exa)[\s\S]{0,40}?'
                     r'\b[0-9a-f]{8}-[0-9a-f]{4}-'
                     r'[0-9a-f]{4}-[0-9a-f]{4}-'
                     r'[0-9a-f]{12}\b'
                     # Xendit-development/PayPal-E21AA/
                     # Adyen-AQE shapes (ui1837d26):
                     # xnd_public_ is the public key
                     # and passes, E21/AQE are length/
                     # digit/upper gated so slugs and
                     # pk_live_/sb_publishable_ public
                     # keys pass, corpus 0 false pos.
                     # Xendit production secret +
                     # Radar prj_*_sk_ secret
                     # (ui0807d27): production
                     # slipped at short body (ion_
                     # inside caught long only),
                     # Radar secret slipped under
                     # the generic sk_ 32 gate;
                     # xnd_public_/prj_*_pk_ public
                     # pass, corpus 0 false pos.
                     r'|\b(?:xnd_development_|xnd_production_)'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|\bprj_(?:live|test)_sk_'
                     r'[A-Za-z0-9]{16,}'
                     # Foursquare fsq3 / AWS Bedrock
                     # ABSK long-term (132 chars) +
                     # bedrock-api-key- short-term
                     # shapes (ui0837d27): all slipped
                     # verbatim; short slugs pass,
                     # corpus 0 false positives.
                     r'|\bfsq3[A-Za-z0-9_-]{28,}={0,2}'
                     r'|\bABSK[A-Za-z0-9+/]{96,}={0,2}'
                     r'|\bbedrock-api-key-[A-Za-z0-9+/=_-]{40,}'
                     # OneSignal org key beside the
                     # gated app key, Ory OAuth/
                     # refresh beside ory_pat_, and
                     # Doppler service-account
                     # dp.sa.<env>. beside dp.st./
                     # ct./pt./scim/audit shapes
                     # (ui0907d27): all slipped
                     # verbatim; short slugs pass,
                     # corpus 0 false positives.
                     r'|\bos_v2_org_[A-Za-z0-9_-]{16,}'
                     r'|\bory_(?:at|rt)_[A-Za-z0-9_-]{20,}'
                     r'|\bdp\.sa\.(?:[a-z]{2,}\.)?'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|\bE21AA(?=[A-Za-z0-9_-]{20,})'
                     r'(?=[A-Za-z0-9_-]*\d)'
                     r'[A-Za-z0-9_-]{20,}'
                     r'|\bAQE[A-Za-z0-9]'
                     r'(?=[A-Za-z0-9+/=_-]{24,})'
                     r'(?=[A-Za-z0-9+/=_-]*\d)'
                     r'(?=[A-Za-z0-9+/=_-]*[a-z])'
                     r'[A-Za-z0-9+/=_-]{24,}'
                     # Midtrans-server/MercadoPago/
                     # Plaid-access shapes (ui1907d26):
                     # Mid-client and the APP_USR
                     # public key (UUID form) and
                     # public-production pass; the
                     # APP_USR access token is gated
                     # by its numeric/date/hex/user-id
                     # segments, Plaid by full UUID,
                     # corpus 0 false positives.
                     r'|\b(?:SB-)?Mid-server-'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|\bAPP_USR-\d{9,}-\d{6}-'
                     r'[0-9a-f]{32}-\d{6,}'
                     r'|\baccess-(?:production|'
                     r'sandbox|development)-'
                     r'[0-9a-f]{8}-[0-9a-f]{4}-'
                     r'[0-9a-f]{4}-[0-9a-f]{4}-'
                     r'[0-9a-f]{12}\b'
                     # Mono live_sk/test_sk, Retell
                     # key_+28hex and Luma luma-api-
                     # shapes (ui1937d26): Mono
                     # live_pk/test_pk public keys
                     # and slugs pass, Retell is
                     # exact-length hex (key_ report
                     # slugs pass), Luma is digit+
                     # uppercase gated so luma-api-
                     # docs slugs pass, corpus 0
                     # false positives.
                     r'|\b(?:live|test)_sk_'
                     r'[A-Za-z0-9]{16,}'
                     r'|\bkey_[0-9a-f]{28}\b'
                     r'|\bluma-api-'
                     r'(?=[A-Za-z0-9_-]{16,})'
                     r'(?=[A-Za-z0-9_-]*\d)'
                     r'(?=[A-Za-z0-9_-]*[A-Z])'
                     r'[A-Za-z0-9_-]{16,}'
                     # Luma legacy luma- shape
                     # (ui2007d26): Dream Machine keys
                     # predate luma-api- and carried
                     # only the plain luma- prefix;
                     # length/digit/upper/lower gated
                     # so luma-dream-machine docs
                     # slugs pass, corpus 0 false pos.
                     r'|\bluma-(?!api-)'
                     r'(?=[A-Za-z0-9_-]{20,})'
                     r'(?=[A-Za-z0-9_-]*\d)'
                     r'(?=[A-Za-z0-9_-]*[A-Z])'
                     r'(?=[A-Za-z0-9_-]*[a-z])'
                     r'[A-Za-z0-9_-]{20,}'
                     # Intercom/New Relic-admin shapes
                     # (ui2037d26): Intercom access
                     # tokens carry the dG9rOi0 base64
                     # head, New Relic admin keys the
                     # NRAA- head (NRAK- user was gated,
                     # NRJS browser key is public and
                     # passes); length/digit/upper/lower
                     # gated, corpus 0 false positives.
                     r'|\bdG9rOi0'
                     r'(?=[A-Za-z0-9=_-]{40,})'
                     r'(?=[A-Za-z0-9=_-]*\d)'
                     r'(?=[A-Za-z0-9=_-]*[A-Z])'
                     r'(?=[A-Za-z0-9=_-]*[a-z])'
                     r'[A-Za-z0-9=_-]{40,}'
                     r'|\bNRAA-[A-Za-z0-9]{20,}'
                     # New Relic Insights/GitLab-feed/
                     # Matrix shapes (ui2107d26):
                     # NRII- insert and NRIQ- query
                     # keys beside NRAA-/NRAK- (NRJS
                     # browser key is public and
                     # passes), GitLab glft- feed and
                     # glimt- incoming-mail tokens
                     # beside glpat-, Matrix syt_
                     # access tokens length/digit/
                     # upper/lower gated so docs
                     # slugs pass; corpus 0 false
                     # positives.
                     r'|\bNR(?:II|IQ)-[A-Za-z0-9]{20,}'
                     r'|\bgl(?:ft|imt)-[A-Za-z0-9_-]{16,}'
                     r'|\bsyt_'
                     r'(?=[A-Za-z0-9_-]{24,})'
                     r'(?=[A-Za-z0-9_-]*\d)'
                     r'(?=[A-Za-z0-9_-]*[A-Z])'
                     r'(?=[A-Za-z0-9_-]*[a-z])'
                     r'[A-Za-z0-9_-]{24,}'
                     # GitLab runner-registration/
                     # trigger/workspace and
                     # DigitalOcean OAuth/refresh
                     # shapes (ui2137d26): glrtr-/
                     # glptt-/glwt- beside glpat-/
                     # gldt-/glrt-/glsoat-, doo_v1_/
                     # dor_v1_ beside dop_v1_; short
                     # slugs pass, corpus 0 false
                     # positives.
                     r'|gl(?:rtr|ptt|wt)-'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|do(?:o|r)_v1_[A-Za-z0-9]{32,}'
                     # Ansible Vault header, Grafana
                     # legacy eyJrIjoi API key, JFrog
                     # cmVmdGtu reference token and
                     # Webex _PF84_ token shapes
                     # (ui2207d26): vault prose and
                     # short eyJrIjoi/cmVmdGtu slugs
                     # pass, corpus 0 false positives.
                     r'|\$ANSIBLE_VAULT;1\.[12];AES256'
                     r'|\beyJrIjoi'
                     r'(?=[A-Za-z0-9+/=_-]{20,})'
                     r'(?=[A-Za-z0-9+/=_-]*\d)'
                     r'[A-Za-z0-9+/=_-]{20,}'
                     r'|\bcmVmdGtu'
                     r'(?=[A-Za-z0-9+/=_-]{20,})'
                     r'(?=[A-Za-z0-9+/=_-]*\d)'
                     r'[A-Za-z0-9+/=_-]{20,}'
                     r'|\b[A-Za-z0-9_-]{16,}_PF84_'
                     r'[A-Za-z0-9_-]{16,}'
                     # CoinGecko CG-, Yandex AQVN,
                     # Convex prod:/dev: deploy-key and
                     # Appwrite standard_ token shapes
                     # (ui2237d26): prose and short
                     # CG-/standard_ slugs pass,
                     # corpus 0 false positives.
                     r'|\bCG-[A-Za-z0-9]{20,}'
                     r'|\bAQVN[A-Za-z0-9_-]{32,}'
                     r'|\b(?:prod|dev):[a-z0-9-]{3,}'
                     r'\|[A-Za-z0-9_-]{20,}'
                     r'|\bstandard_[A-Za-z0-9]{32,}'
                     # Sentry user sntryu_ beside
                     # sntrys_, Shopify shppa_/shpss_/
                     # shpca_ beside shpat_, FCM legacy
                     # AAAA...:APA91b server key and
                     # Teams incoming-webhook URL shapes
                     # (ui2337d26): prose/short slugs
                     # pass, corpus 0 false positives.
                     r'|\bsntryu_[A-Za-z0-9_-]{20,}'
                     r'|\bshp(?:pa|ss|ca)_[A-Za-z0-9]{16,}'
                     r'|\bAAAA[A-Za-z0-9_-]{7,}:APA91b'
                     r'[A-Za-z0-9_-]{20,}'
                     r'|(?:outlook\.office\.com/webhook/'
                     r'|[a-z0-9-]+\.webhook\.office\.com'
                     r'/webhookb2/)[A-Za-z0-9@/_-]{20,}'
                     # Amazon MWS/LWA, Dynatrace,
                     # Cloudflare Origin CA, Doppler,
                     # Vault, Fly.io and LaunchDarkly
                     # shapes (ui0007d27): the Amazon/
                     # Dynatrace/Origin forms slipped
                     # the generic gate (separators),
                     # Doppler/Vault prefixes already
                     # guarded in SettingsInput but
                     # unnamed here; prose/short slugs
                     # and v1.0- version prose pass,
                     # corpus 0 false positives.
                     r'|\bamzn\.mws\.[0-9a-f]{8}-'
                     r'[0-9a-f]{4}-[0-9a-f]{4}-'
                     r'[0-9a-f]{4}-[0-9a-f]{12}\b'
                     r'|\bamzn1\.oa2-cs\.v1\.'
                     r'[0-9a-f]{32,}'
                     r'|\bAtz[ar]\|[A-Za-z0-9_-]{20,}'
                     r'|\bdt0[a-z][0-9]{2}\.'
                     r'[A-Za-z0-9_-]{16,}\.'
                     r'[A-Za-z0-9_-]{32,}'
                     r'|\bv1\.0-'
                     r'(?=[A-Za-z0-9_-]{40,})'
                     r'(?=[A-Za-z0-9_-]*\d)'
                     r'(?=[A-Za-z0-9_-]*[A-Z])'
                     r'(?=[A-Za-z0-9_-]*[a-z])'
                     r'[A-Za-z0-9_-]{40,}'
                     r'|\bdp\.(?:st|ct|pt|scim|audit)\.'
                     r'(?:[a-z]{2,}\.)?[A-Za-z0-9_-]{16,}'
                     r'|\bhv[sbr]\.[A-Za-z0-9_-]{16,}'
                     r'|\bFlyV1\s+f[mo]1_'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|\b(?:sdk|api|mob)-[0-9a-f]{8}-'
                     r'[0-9a-f]{4}-[0-9a-f]{4}-'
                     r'[0-9a-f]{4}-[0-9a-f]{12}\b'
                     # crates.io cio, Yandex OAuth
                     # y0__, Kaggle KGAT_, Fauna fnA,
                     # Akamai akab-, Honeycomb hcmk_
                     # and Roboflow rf_ shapes
                     # (ui0107d27): every one slipped
                     # the generic gate (separators or
                     # an unnamed prefix); cio/fnA/rf_
                     # are length/digit/upper gated so
                     # prose and short slugs pass,
                     # corpus 0 false positives.
                     r'|\bcio(?=[A-Za-z0-9]{32}\b)'
                     r'(?=[A-Za-z0-9]*\d)'
                     r'(?=[A-Za-z0-9]*[A-Z])'
                     r'[A-Za-z0-9]{32}\b'
                     r'|\by0__[A-Za-z0-9_-]{20,}'
                     r'|\bKGAT_[A-Za-z0-9_-]{20,}'
                     r'|\bfnA[A-Z]'
                     r'(?=[A-Za-z0-9_-]{32,})'
                     r'(?=[A-Za-z0-9_-]*\d)'
                     r'(?=[A-Za-z0-9_-]*[A-Z])'
                     r'[A-Za-z0-9_-]{32,}'
                     r'|\bakab-[A-Za-z0-9]{16,}-'
                     r'[A-Za-z0-9]{16,}\b'
                     r'|\bhcmk_[A-Za-z0-9_-]{16,}'
                     r'|\brf_(?=[A-Za-z0-9]{20,})'
                     r'(?=[A-Za-z0-9]*\d)'
                     r'(?=[A-Za-z0-9]*[A-Z])'
                     r'[A-Za-z0-9]{20,}'
                     # Duffel duffel_, EasyPost
                     # EZAK/EZTK, Frame.io fio-u-,
                     # HubSpot pat-na1-/pat-eu1-,
                     # Prefect pnu_, Samsara
                     # samsara_api_, Shippo
                     # shippo_live/test_ and
                     # Typeform tfp_ shapes
                     # (ui0137d27): every one slipped
                     # the generic gate (separators
                     # or an unnamed prefix);
                     # EZAK/EZTK is length/digit/
                     # upper gated so prose and
                     # short slugs pass, corpus 0
                     # false positives.
                     r'|\bduffel_(?:test|live)_'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|\bEZ[AT]K'
                     r'(?=[A-Za-z0-9]{32,}\b)'
                     r'(?=[A-Za-z0-9]*\d)'
                     r'(?=[A-Za-z0-9]*[A-Z])'
                     r'[A-Za-z0-9]{32,}\b'
                     r'|\bfio-u-[A-Za-z0-9_-]{20,}'
                     r'|\bpat-(?:na|eu)1-'
                     r'[A-Za-z0-9-]{20,}'
                     r'|\bpnu_[A-Za-z0-9_-]{20,}'
                     r'|\bsamsara_api_'
                     r'[A-Za-z0-9_-]{16,}'
                     r'|\bshippo_(?:live|test)_'
                     r'[A-Za-z0-9]{20,}'
                     r'|\btfp_[A-Za-z0-9_-]{20,}'
                     # Ory ory_pat_, Cal.com
                     # cal_live/test_, Covalent cqt_,
                     # QuickNode QN_ and Teamwork twp_
                     # shapes (ui0207d27): every one
                     # slipped the generic gate
                     # (separators or an unnamed
                     # prefix); Sonar squ_/sqa_/sqp_
                     # and Asana 1/...: already caught
                     # generically, prose/short slugs
                     # pass, corpus 0 false positives.
                     r'|\bory_pat_[A-Za-z0-9_-]{20,}'
                     r'|\bcal_(?:live|test)_'
                     r'[A-Za-z0-9_-]{20,}'
                     r'|\bcqt_[A-Za-z0-9_-]{20,}'
                     r'|\bQN_[A-Za-z0-9_-]{20,}'
                     r'|\btwp_[A-Za-z0-9_-]{20,}'
                     # Builder bpk-, Airtable
                     # pat<14>.<...>, ClickUp pk_,
                     # Contentstack blt and
                     # Cloudflare cfut_/cfat_ shapes
                     # (ui0237d27): every one slipped
                     # the generic gate at probed
                     # lengths (separators or an
                     # unnamed prefix); prose/short
                     # slugs pass, corpus 0 false
                     # positives.
                     r'|\bbpk-[A-Za-z0-9_-]{20,}'
                     r'|\bpat[A-Za-z0-9]{14}\.'
                     r'[A-Za-z0-9_-]{20,}'
                     r'|\bpk_[0-9][A-Za-z0-9]{20,}'
                     r'|\bblt[A-Za-z0-9]{20,}'
                     r'|\bcf(?:ut|at)_'
                     r'[A-Za-z0-9_-]{20,}'
                     r'|ASIA[0-9A-Z]{16}'
                     # Assignment names one step wider:
                     # secret_key/auth_token/refresh_token/
                     # private_key/access_key and the bare
                     # token/secret quoted forms stored
                     # verbatim (only api_key/access_token/
                     # client_secret/password were named).
                     # Prefixed *_key/*_seed/*_pin/
                     # *_otp/*_csrf assignments join
                     # the *_secret/*_token class
                     # (ui1507d26); sort/public/cache/
                     # partition/foreign/unique/primary
                     # and lookup-style key teaching
                     # passes, corpus 0 false positives.
                     r'|(?i:(?:(?<![A-Za-z0-9_])(?!(?:public|sort|'
                     r'partition|foreign|unique|primary|'
                     r'cache|row|index|lookup|group|join|'
                     r'match|search|dedup|idempotency)'
                     r'[-_])(?:[a-z]+[-_])+'
                     r'(?:key|seed|pin|otp|csrf|salt)|'
                     r'api[-_]?key|access[-_]?token|'
                     r'client[-_]?secret|secret[-_]?key|'
                     r'secret[-_]?access[-_]?key|'
                     r'encryption[-_]?key|signing[-_]?key|'
                     r'master[-_]?key|'
                     # Passphrase/passcode, subscription/
                     # shared/account/storage key,
                     # connection-string and value-gated
                     # code assignments (ui0507d26).
                     r'passphrase|passcode|'
                     r'subscription[-_]?key|shared[-_]?key|'
                     r'account[-_]?key|storage[-_]?key|'
                     r'connection[-_]?string|'
                     r'database[-_]?url|recovery[-_]?code|'
                     r'backup[-_]?code|device[-_]?code|'
                     r'mfa[-_]?code|login[-_]?code|'
                     r'totp[-_]?code|sms[-_]?code|'
                     r'email[-_]?code|signin[-_]?code|'
                     r'signup[-_]?code|pin[-_]?code|'
                     r'confirm[-_]?code|'
                     r'activation[-_]?code|'
                     # License/auth/ssh/database/project/
                     # workspace/tenant/vendor/merchant
                     # key + verification/security/access/
                     # invite/otp/reset/auth code
                     # assignments (ui0537d26); sort_key
                     # teaching still passes.
                     r'license[-_]?key|auth[-_]?key|'
                     r'ssh[-_]?key|database[-_]?key|'
                     r'project[-_]?key|workspace[-_]?key|'
                     r'tenant[-_]?key|vendor[-_]?key|'
                     r'merchant[-_]?key|'
                     r'verification[-_]?code|'
                     r'security[-_]?code|access[-_]?code|'
                     r'invite[-_]?code|otp[-_]?code|'
                     r'reset[-_]?code|auth[-_]?code|'
                     # Webhook/signing/api/app/consumer
                     # secret + client/server/app key +
                     # claim/redemption/unlock/gift code
                     # assignments (ui0607d26; quoted
                     # *_secret already rode the bare
                     # secret name, unquoted did not;
                     # sort_key still passes).
                     r'webhook[-_]?secret|'
                     r'signing[-_]?secret|api[-_]?secret|'
                     r'app[-_]?secret|consumer[-_]?secret|'
                     r'client[-_]?key|server[-_]?key|'
                     r'app[-_]?key|claim[-_]?code|'
                     r'redemption[-_]?code|unlock[-_]?code|'
                     r'gift[-_]?code|'
                     # Consumer/partner/service/deploy/
                     # integration/webhook key + voucher/
                     # coupon/promo/discount/referral/
                     # invitation/confirmation/pairing/
                     # registration/enrollment/one-time
                     # code assignments (ui0637d26);
                     # sort/public key still pass.
                     r'consumer[-_]?key|partner[-_]?key|'
                     r'service[-_]?key|deploy[-_]?key|'
                     r'integration[-_]?key|'
                     r'webhook[-_]?key|voucher[-_]?code|'
                     r'coupon[-_]?code|promo[-_]?code|'
                     r'discount[-_]?code|'
                     r'referral[-_]?code|'
                     r'invitation[-_]?code|'
                     r'confirmation[-_]?code|'
                     r'pairing[-_]?code|'
                     r'registration[-_]?code|'
                     r'enrollment[-_]?code|'
                     r'one[-_]?time[-_]?code|'
                     r'private[-_]?key|auth[-_]?token|'
                     r'refresh[-_]?token|access[-_]?key|'
                     r'session[-_]?(?:token|id)|'
                     r'password|passwd|token|secret)'
                     # JSON/XML credential assignment: the
                     # closing quote/tag between name and
                     # separator ({"api_key": "..."},
                     # <api_key>...</api_key>) stored
                     # verbatim (ui0107d26).
                     r'(?:["\']?\s*[:=]\s*["\']|>\s*)'
                     # Quoted placeholders are teaching
                     # text, not secrets, but the
                     # placeholder exemption is anchored
                     # at the value start: matching
                     # anywhere let api_key="zzYourzz.."
                     # pass, while "<redacted>" was
                     # falsely rejected (ui0107d26).
                     r'(?!(?:<[^"\']{0,30}>|your[-_ ]|'
                     r'example[-_ ]|placeholder|changeme|'
                     # insert-/replace-/sample-/dummy-/
                     # todo- anchored teaching values are
                     # placeholders too (ui0137d26).
                     r'insert[-_ ]|replace[-_ ]|sample[-_ ]|'
                     r'dummy[-_ ]|todo[-_ ]|'
                     r'xxxx|redacted(?![0-9a-z])|\*\*\*))'
                     r'[^"\'\s<]{8,}(?:["\']|\s*<))'
                     # Unquoted assignment, Basic/Cookie
                     # headers, URL credentials and webhook
                     # shapes stored verbatim before; the
                     # unquoted form needs a digit+letter
                     # value so teaching prose passes. Bare
                     # token/secret stay quoted-only (Office
                     # teaching writes token=<name>).
                     # Root class (ui0707d26, widened
                     # ui0737d26 to *_code/*_password/
                     # *_passphrase): every prefixed
                     # *_secret/*_token name
                     # (captcha_secret, webhook_token,
                     # ...) stored verbatim unquoted
                     # while the quoted form rode the
                     # bare name; digit+letter gated,
                     # corpus 0 false positives.
                     r'|(?i:(?:(?:[a-z]+[-_])+(?:secret|token|code|password|passphrase|credential|auth|signature|session|cookie|pass|pwd)|'
                     # Same *_key/*_seed/*_pin/*_otp/
                     # *_csrf names unquoted, same
                     # teaching-key exclusions and
                     # digit+letter gate (ui1507d26).
                     r'(?<![A-Za-z0-9_])(?!(?:public|sort|partition|'
                     r'foreign|unique|primary|cache|row|'
                     r'index|lookup|group|join|match|'
                     r'search|dedup|idempotency)[-_])'
                     r'(?:[a-z]+[-_])+'
                     r'(?:key|seed|pin|otp|csrf|salt)|'
                     r'api[-_]?key|access[-_]?token|'
                     r'client[-_]?secret|secret[-_]?key|'
                     r'secret[-_]?access[-_]?key|'
                     r'encryption[-_]?key|signing[-_]?key|'
                     r'master[-_]?key|'
                     # Passphrase/passcode, subscription/
                     # shared/account/storage key,
                     # connection-string and value-gated
                     # code assignments (ui0507d26).
                     r'passphrase|passcode|'
                     r'subscription[-_]?key|shared[-_]?key|'
                     r'account[-_]?key|storage[-_]?key|'
                     r'connection[-_]?string|'
                     r'database[-_]?url|recovery[-_]?code|'
                     r'backup[-_]?code|device[-_]?code|'
                     r'mfa[-_]?code|login[-_]?code|'
                     r'totp[-_]?code|sms[-_]?code|'
                     r'email[-_]?code|signin[-_]?code|'
                     r'signup[-_]?code|pin[-_]?code|'
                     r'confirm[-_]?code|'
                     r'activation[-_]?code|'
                     # License/auth/ssh/database/project/
                     # workspace/tenant/vendor/merchant
                     # key + verification/security/access/
                     # invite/otp/reset/auth code
                     # assignments (ui0537d26); sort_key
                     # teaching still passes.
                     r'license[-_]?key|auth[-_]?key|'
                     r'ssh[-_]?key|database[-_]?key|'
                     r'project[-_]?key|workspace[-_]?key|'
                     r'tenant[-_]?key|vendor[-_]?key|'
                     r'merchant[-_]?key|'
                     r'verification[-_]?code|'
                     r'security[-_]?code|access[-_]?code|'
                     r'invite[-_]?code|otp[-_]?code|'
                     r'reset[-_]?code|auth[-_]?code|'
                     # Webhook/signing/api/app/consumer
                     # secret + client/server/app key +
                     # claim/redemption/unlock/gift code
                     # assignments (ui0607d26; quoted
                     # *_secret already rode the bare
                     # secret name, unquoted did not;
                     # sort_key still passes).
                     r'webhook[-_]?secret|'
                     r'signing[-_]?secret|api[-_]?secret|'
                     r'app[-_]?secret|consumer[-_]?secret|'
                     r'client[-_]?key|server[-_]?key|'
                     r'app[-_]?key|claim[-_]?code|'
                     r'redemption[-_]?code|unlock[-_]?code|'
                     r'gift[-_]?code|'
                     # Same key/code names unquoted, plus
                     # jwt/session/cookie/encryption/
                     # master/shared/server secret and
                     # bearer/id/csrf/api token: quoted
                     # *_secret/*_token rode the bare
                     # names, unquoted did not
                     # (ui0637d26).
                     r'consumer[-_]?key|partner[-_]?key|'
                     r'service[-_]?key|deploy[-_]?key|'
                     r'integration[-_]?key|'
                     r'webhook[-_]?key|voucher[-_]?code|'
                     r'coupon[-_]?code|promo[-_]?code|'
                     r'discount[-_]?code|'
                     r'referral[-_]?code|'
                     r'invitation[-_]?code|'
                     r'confirmation[-_]?code|'
                     r'pairing[-_]?code|'
                     r'registration[-_]?code|'
                     r'enrollment[-_]?code|'
                     r'one[-_]?time[-_]?code|'
                     r'jwt[-_]?secret|session[-_]?secret|'
                     r'cookie[-_]?secret|'
                     r'encryption[-_]?secret|'
                     r'master[-_]?secret|shared[-_]?secret|'
                     r'server[-_]?secret|bearer[-_]?token|'
                     r'id[-_]?token|csrf[-_]?token|'
                     r'api[-_]?token|'
                     r'private[-_]?key|auth[-_]?token|'
                     r'refresh[-_]?token|access[-_]?key|'
                     r'session[-_]?(?:token|id)|'
                     r'password|passwd)'
                     r'["\']?\s*[:=]\s*'
                     r'(?!(?:<[^>\s"\']*>|your[-_]|'
                     r'example[-_]|placeholder|changeme|'
                     r'insert[-_]|replace[-_]|sample[-_]'
                     r'|dummy[-_]|todo[-_]|'
                     r'xxxx|redacted(?![0-9a-z])))'
                     r'(?=[^\s"\']{10,})(?=[^\s"\']*\d)'
                     r'(?=[^\s"\']*[A-Za-z])[^\s"\']{10,})'
                     # Connection strings: Azure AccountKey/
                     # SharedAccessKey and ;Pwd= stored
                     # verbatim (no quotes, no digit+letter
                     # guarantee on base64 keys).
                     r'|(?i:(?:accountkey|sharedaccesskey|'
                     r'sharedaccesssignature)'
                     r'\s*=\s*[A-Za-z0-9+/]{16,}={0,2})'
                     r'|(?i:sharedaccesssignature\s*=\s*'
                     r'[^;\s"\']{8,})'
                     r'|(?i:(?:^|;)\s*pwd\s*=\s*[^;\s"\']{8,})'
                     # connection-string password: a short
                     # Password= beside Server=/Database=
                     # context stored verbatim; sheet-
                     # protection teaching (Password=1234
                     # example, no DSN context) still passes.
                     r'|(?i:(?:server|data\s*source|'
                     r'initial\s*catalog|database|uid|'
                     r'user\s*id)\s*=[^;\n]*;[^;\n]*?'
                     r'(?:password|pwd)\s*=\s*'
                     r'(?!(?:example|your[-_]|placeholder|'
                     r'changeme|xxxx|<))[^;\s"\']{4,})'
                     r'|(?i:(?:password|pwd)\s*=\s*'
                     r'(?!(?:example|your[-_]|placeholder|'
                     r'changeme|xxxx|<))[^;\s"\']{4,}'
                     r'\s*;[^;\n]*?(?:server|data\s*source|'
                     r'initial\s*catalog|database|uid|'
                     r'user\s*id)\s*=)'
                     r'|(?i:authorization)\s*:\s*(?i:basic|digest)'
                     r'\s+[A-Za-z0-9+/=_-]{12,}'
                     r'|(?i:(?:set-)?cookie)\s*:\s*'
                     r'[^\s;=]{1,64}=[^\s;]{8,}'
                     # Any scheme, not just http: mongodb/
                     # postgres/redis credentials in taught
                     # text stored verbatim.
                     r'|(?i:[a-z][a-z0-9+.-]*://'
                     r'[^\s/@:]+:[^\s/@]+@)'
                     r'|hooks\.slack\.com/services/'
                     r'T[A-Z0-9]+/B[A-Z0-9]+/[A-Za-z0-9]+'
                     r'|discord(?:app)?\.com/api/webhooks/'
                     r'\d+/[A-Za-z0-9_-]+'
                     r'|SG\.[A-Za-z0-9_-]{16,}\.'
                     r'[A-Za-z0-9_-]{16,}',
                     r[field]):
            return 'secret-in-text'
    if str(r.get('app', '')).strip().casefold() not in APPS:
        return 'unknown-app'
    # A source must be one URL with a host: inner
    # whitespace ('https://exa mple.com') or a bare
    # scheme ('https://') stored a broken provenance
    # link into the embedded corpus.
    source = r['source'].strip()
    # Scheme case is not significant ('HTTPS://...' is
    # the same URL); rejecting it lost honest records.
    if not source[:8].casefold().startswith(
            ('https://', 'http://')) \
            or any(c.isspace() for c in source) \
            or '\\' in source:
        return 'source-not-url'
    try:
        parsed = urlparse(source)
    except ValueError:
        # Malformed IPv6 literal ('https://[::1/x'):
        # urlparse itself raises, crashing the whole
        # ingest instead of skipping one bad record.
        return 'source-not-url'
    if not parsed.netloc or not parsed.hostname:
        # 'https://:443/x' has a netloc but no host.
        return 'source-not-url'
    if re.fullmatch(r'[0-9.]+', parsed.hostname):
        try:
            ipaddress.IPv4Address(parsed.hostname)
        except ValueError:
            return 'source-not-url'
    # Hex-IP host ('https://0x7f000001/x') is the same
    # non-canonical address in another spelling; browsers
    # resolve it to 127.0.0.1 while the stored provenance
    # reads as a name.
    if re.fullmatch(r'0[xX][0-9a-fA-F]+', parsed.hostname):
        return 'source-not-url'
    # Hex-dotted form ('https://0x7f.0.0.1/x', '0x7f.1')
    # is the same non-canonical address one label in:
    # every label numeric/hex and at least one hex.
    if re.fullmatch(r'(?:0[xX][0-9a-fA-F]+|[0-9]+)'
                    r'(?:\.(?:0[xX][0-9a-fA-F]+|[0-9]+))*',
                    parsed.hostname) \
            and re.search(r'0[xX]', parsed.hostname):
        return 'source-not-url'  # hex-dotted IP host
    # A private/loopback/link-local IP or localhost is
    # not public provenance (metadata-endpoint and LAN
    # addresses stored as the record's source).
    host = parsed.hostname.rstrip('.')
    if host == 'localhost' or host.endswith('.localhost'):
        return 'source-not-url'
    # Private/reserved suffixes and non-DNS host shapes
    # are not public provenance either: metadata.google
    # .internal, printer.local, a single-label intranet
    # host, underscore/empty/hyphen-edge labels.
    if ':' not in host:
        labels = host.split('.')
        if len(labels) < 2:
            return 'source-not-url'  # single-label host
        if any(not re.fullmatch(r'[a-z0-9](?:[a-z0-9-]*'
                                r'[a-z0-9])?', label)
               for label in labels):
            return 'source-not-url'
        if labels[-1] in ('local', 'internal', 'lan',
                          'home', 'corp', 'intranet',
                          'arpa', 'onion', 'test',
                          'invalid', 'example') \
                or host in ('example.com', 'example.net',
                            'example.org'):
            return 'source-not-url'
    try:
        ip = ipaddress.ip_address(host)
    except ValueError:
        ip = None
    if ip is not None and not ip.is_global:
        return 'source-not-url'
    # secret path segment ('/token/abc123', '/api-key=..'):
    # the same leakage as a secret query param, stored
    # verbatim into the embedded corpus.
    # Percent-decoded first ('/%74oken/abc' is the same
    # segment), more segment names (auth/key/credential/
    # passwd), and Java-style path params
    # ('/x;jsessionid=abc') are the same leakage.
    # urlparse splits ';params' off the last segment
    # into .params, so the path alone never carried
    # the jsessionid.
    decoded_path = unquote(unquote(
        parsed.path + (';' + parsed.params
                       if parsed.params else '')))
    # compound token/secret path segments
    # (/auth-token/<v>, /client-secret/<v>) are the
    # same leakage one component in (ui0137d26); a
    # docs slug (/token-guide-2026, /key-concepts/)
    # has no secret component + value and passes.
    if re.search(r'/(?:[a-z]+[-_])?(?:tokens?|secrets?|'
                 r'api[-_]?key|apikey|'
                 r'password|passwd|pwd|pass|cookie|jwt|otp|'
                 r'csrf|sessions?|auth|keys?|'
                 r'credentials?|private|oauth2?|bearer|'
                 r'access[-_]?token)(?:[/=;][^/\s]+)',
                 decoded_path, re.IGNORECASE) \
            or re.search(r';(?:jsessionid|phpsessid|sessionid|sid'
                         r'|token|auth|csrf|api[-_]?key|session'
                         r'|access[-_]?token)=[^/\s;]+',
                         decoded_path, re.IGNORECASE) \
            or re.search(r'/(?:reset|verify|magic|confirm|invite'
                         r'|activate|activation|unsubscribe'
                         # Compound/reversed and sibling
                         # token paths (ui0407d26): docs
                         # slugs still pass, the 16+
                         # digit+letter bar is unchanged.
                         r'|password[-_]reset'
                         r'|email[-_](?:verification|confirmation)'
                         r'|activate[-_]account|invitation'
                         r'|recover(?:y)?|claim|redeem'
                         r'|share[d]?|download|join|register'
                         r'|onboarding|magic[-_]login|login'
                         r'|signin|confirm[-_]account'
                         # SSO/enroll/provision/setup/
                         # install/revoke/deactivate token
                         # paths, same bar (ui0437d26).
                         r'|sso|enroll|provision|setup'
                         r'|install|revoke|deactivate'
                         # Optout/checkout/invoice/
                         # voucher/gift-card/ticket/
                         # billing/payment token paths,
                         # same bar (ui0507d26; forgot-/
                         # change-password already ride
                         # the compound password segment).
                         r'|optout|checkout|invoice'
                         r'|voucher|gift[-_]card|ticket'
                         r'|billing|payment'
                         # Approval/authorize/callback/
                         # webhook/export/backup/restore/
                         # connect/impersonate/sudo token
                         # paths, same bar (ui0537d26).
                         r'|approval|authorize|callback'
                         r'|webhook|export|backup|restore'
                         r'|connect|impersonate|sudo'
                         # Consent/grant/delegate/
                         # transfer/migrate/handover/
                         # accept/decline token paths,
                         # same bar (ui0607d26).
                         r'|consent|grant|delegate'
                         r'|transfer|migrate|handover'
                         r'|accept|decline'
                         # Unlock/approve/reject/deny/
                         # cancel/renew/pause/resume/
                         # deploy/rollback/publish/
                         # unpublish/unshare/clone/import/
                         # sync/pairing/passwordless/saml/
                         # oidc token paths, same bar
                         # (ui0637d26).
                         r'|unlock|approve|reject|deny'
                         r'|cancel|renew|pause|resume'
                         r'|deploy|rollback|publish'
                         r'|unpublish|unshare|clone|import'
                         r'|sync|pairing|passwordless'
                         r'|saml|oidc'
                         # Enable/disable/suspend/archive/
                         # delete/remove/refund/payout/
                         # withdraw/upload/leave/promote/
                         # demote/assign/validate/
                         # invalidate/upgrade/downgrade/
                         # optin/sign/attest/certify token
                         # paths, same bar (ui0707d26).
                         # Follow/block/mute/pin/star/
                         # bookmark/vote/subscribe token
                         # paths, same bar (ui0737d26).
                         r'|follow|unfollow|block|unblock'
                         r'|mute|unmute|pin|unpin|star'
                         r'|bookmark|vote|subscribe'
                         # Like/repost/reply/comment/
                         # message/notify/schedule/book/
                         # reserve/order/print token
                         # paths, same bar (ui1407d26).
                         r'|like|unlike|repost|reply'
                         r'|comment|message|notify'
                         r'|schedule|book|reserve|order'
                         r'|print'
                         # Send/resend/forward/rotate/
                         # regenerate/escalate/merge/
                         # restart/pay/apply/submit/
                         # logout/signup token paths,
                         # same bar (ui1437d26); docs/
                         # guide/search/view slugs pass.
                         r'|send|resend|forward|rotate'
                         r'|regenerate|escalate|merge'
                         r'|restart|pay|apply|submit'
                         r'|logout|signup'
                         # Edit/update/create/trigger/
                         # execute/invoke/start/stop/run/
                         # copy/duplicate/move/rename
                         # token paths, same bar
                         # (ui1507d26); docs/guide/search/
                         # view slugs pass.
                         r'|edit|update|create|trigger'
                         r'|execute|invoke|start|stop|run'
                         r'|copy|duplicate|move|rename'
                         # Generate/open/preview/build/
                         # convert/process/fetch/close/
                         # lock/render token paths, same
                         # bar (ui1537d26); docs/guide/
                         # search/view slugs pass.
                         r'|generate|open|preview|build'
                         r'|convert|process|fetch|close'
                         r'|lock|render'
                         # Check/scan/parse/audit/debug
                         # token paths, same bar
                         # (ui1637d26); docs/guide/
                         # search/view slugs pass.
                         r'|check|scan|parse|audit|debug'
                         r'|enable|disable|suspend|archive'
                         r'|delete|remove|refund|payout'
                         r'|withdraw|upload|leave|promote'
                         r'|demote|assign|validate'
                         r'|invalidate|upgrade|downgrade'
                         r'|optin|sign|attest|certify'
                         r'|verify[-_]account'
                         r'|account[-_]activation)'
                         r'(?:[-_](?:password|email|link|account))?/'
                         r'(?=[A-Za-z0-9_-]{16,}(?:/|$))'
                         r'(?=[A-Za-z0-9_-]*\d)'
                         r'(?=[A-Za-z0-9_-]*[A-Za-z])'
                         r'[A-Za-z0-9_-]{16,}',
                         decoded_path, re.IGNORECASE):
        # /reset/<token> and /verify-email/<token>
        # source paths carry the same secret as a
        # ?token= param (ui0107d26); a docs slug
        # (/reset-password-guide-2026) has no such
        # token segment and still passes.
        return 'source-secret-param'
    # Secret-bearing query/fragment parameters are the
    # same leakage as embedded credentials: the source
    # is stored verbatim into the embedded corpus.
    for part in (parsed.query, parsed.fragment):
        # ';' is a separator too (parse_qsl splits only
        # '&'), and spelling variants (api-key, x-api-key,
        # access-token, X-Amz-Signature, token[]) are the
        # same secret under another name.
        for key, _value in parse_qsl(part.replace(';', '&'),
                                     keep_blank_values=True):
            # Double-encoded keys ('%2574oken') decode
            # once in parse_qsl and slipped past.
            k = unquote(key).strip().casefold()
            # oauth code: ?code=<value> is an
            # authorization code, the same leakage as
            # ?token= (ui0107d26); a short/docs code
            # value without digit+letter still passes.
            if k in ('code', 'authcode', 'auth_code',
                     'verification_code', 'reset_code',
                     # Value-gated sibling codes/link
                     # (ui0407d26); a docs value without
                     # digit+letter still passes.
                     'otp_code', 'invite_code',
                     'confirmation_code', 'security_code',
                     'access_code', 'magic_link',
                     # Recovery/backup/device/mfa/login
                     # codes, same value gate (ui0437d26).
                     'recovery_code', 'backup_code',
                     'device_code', 'mfa_code',
                     'login_code',
                     # Totp/sms/email/signin/signup/pin/
                     # confirm/activation codes, same
                     # value gate (ui0507d26).
                     'totp_code', 'sms_code',
                     'email_code', 'signin_code',
                     'signup_code', 'pin_code',
                     'confirm_code',
                     'activation_code',
                     # Pairing/registration/enrollment/
                     # one-time/2fa codes, same value
                     # gate (ui0537d26).
                     'pairing_code', 'registration_code',
                     'enrollment_code', 'one_time_code',
                     '2fa_code',
                     # Claim/redemption/unlock/gift
                     # codes, same value gate
                     # (ui0607d26).
                     'claim_code', 'redemption_code',
                     'unlock_code', 'gift_code',
                     # Voucher/coupon/promo/discount/
                     # referral/invitation codes, same
                     # value gate (ui0637d26).
                     'voucher_code', 'coupon_code',
                     'promo_code', 'discount_code',
                     'referral_code',
                     'invitation_code',
                     # Magic/sso/biometric/fingerprint/
                     # saml/oidc codes, same value gate
                     # (ui0707d26).
                     'magic_code', 'sso_code',
                     'biometric_code',
                     'fingerprint_code', 'saml_code',
                     # Passkey/webauthn/authenticator/
                     # hardware codes, same value gate
                     # (ui0737d26).
                     'passkey_code', 'webauthn_code',
                     # Cookie/jwt/bearer/csrf/challenge/
                     # captcha codes, same value gate
                     # (ui1407d26); status/error code
                     # pass.
                     'cookie_code', 'jwt_code',
                     'bearer_code', 'csrf_code',
                     'challenge_code', 'captcha_code',
                     # Join/guest/tracking/register
                     # codes, same value gate
                     # (ui1437d26); status/error code
                     # pass.
                     'join_code', 'guest_code',
                     'tracking_code', 'register_code',
                     'authenticator_code',
                     'hardware_code',
                     'oidc_code') \
                    and len(_value) >= 12 \
                    and any(c.isdigit() for c in _value) \
                    and any(c.isalpha() for c in _value):
                return 'source-secret-param'
            # Generic *_key params (ui1507d26): the
            # named-key list below never catches a
            # vendor spelling (acme_key=); sort/
            # public/cache/partition/foreign/unique/
            # primary and lookup-style keys pass.
            # Generic *_code/*_cookie params are
            # value-gated like the named codes;
            # status/error/http/response and locale
            # codes pass.
            # Generic *_seed/*_otp/*_csrf/*_jwt/
            # *_bearer/*_auth params (ui1537d26):
            # the named list never catches a vendor
            # spelling (acme_seed=); value-gated
            # like the named codes so short/docs
            # values pass.
            # Generic *_pin/*_pwd/*_pass/*_private
            # params (ui1637d26): same vendor-
            # spelling gap, same value gate so
            # short/docs values pass.
            # Generic *_salt params (ui1707d26):
            # same vendor-spelling gap, same
            # value gate. *_hash is NOT added:
            # file/commit checksums are public
            # teaching values, so a *_hash gate
            # is not provably safe.
            if (k.endswith(('_seed', '_otp', '_csrf',
                            '_jwt', '_bearer', '_auth',
                            '_pin', '_pwd', '_pass',
                            '_private', '_salt'))
                    and len(_value) >= 12
                    and any(c.isdigit()
                            for c in _value)
                    and any(c.isalpha()
                            for c in _value)):
                return 'source-secret-param'
            if (k.endswith('_key') and k not in (
                    'sort_key', 'public_key',
                    'cache_key', 'partition_key',
                    'foreign_key', 'unique_key',
                    'primary_key', 'row_key',
                    'index_key', 'lookup_key',
                    'group_key', 'join_key',
                    'match_key', 'search_key',
                    'dedup_key', 'idempotency_key')) \
                    or ((k.endswith('_code')
                         or k.endswith('_cookie'))
                        and k not in (
                            'status_code', 'error_code',
                            'http_code', 'response_code',
                            'country_code',
                            'currency_code',
                            'language_code',
                            'postal_code', 'zip_code',
                            'area_code', 'item_code',
                            'product_code')
                        and len(_value) >= 12
                        and any(c.isdigit()
                                for c in _value)
                        and any(c.isalpha()
                                for c in _value)):
                return 'source-secret-param'
            if k in ('key', 'auth', 'sig', 'awsaccesskeyid',
                     'authorization',
                     'sid', 'csrf', 'credential', 'credentials',
                     'otp', 'jwt', 'pwd', 'pass', 'private',
                     'bearer', 'cookie', 'phpsessid',
                     'jsessionid',
                     # Sibling secret params (ui0407d26);
                     # sort_key/partition_key/public_key
                     # still pass.
                     'auth_key', 'activation_key',
                     'license_key', 'ssh_key',
                     'cookie_value',
                     # Passphrase/passcode, subscription/
                     # shared/account/storage keys and
                     # connection-string params carry the
                     # same secret (ui0437d26);
                     # sort_key/partition_key still pass.
                     'passphrase', 'passcode',
                     'subscription_key', 'shared_key',
                     'account_key', 'storage_key',
                     'connection_string',
                     'database_url',
                     # Server/service/client/app/webhook/
                     # deploy/integration/partner keys
                     # (ui0507d26); sort/partition/public/
                     # foreign/unique/primary key pass.
                     'server_key', 'service_key',
                     'client_key', 'app_key',
                     'webhook_key', 'deploy_key',
                     'integration_key',
                     'partner_key',
                     # Database/project/workspace/tenant/
                     # vendor/merchant keys (ui0537d26);
                     # sort/partition/public pass.
                     'database_key', 'project_key',
                     'workspace_key', 'tenant_key',
                     'vendor_key', 'merchant_key',
                     # Cookie/jwt/bearer/csrf keys
                     # (ui0707d26); sort/public pass.
                     'cookie_key', 'jwt_key',
                     'bearer_key', 'csrf_key',
                     # Otp/mfa/totp/pin/recovery/backup/
                     # device/login keys (ui0737d26);
                     # sort/public pass.
                     'otp_key', 'mfa_key', 'totp_key',
                     'pin_key', 'recovery_key',
                     # Captcha/challenge keys
                     # (ui1407d26); sort/public pass.
                     'captcha_key', 'challenge_key',
                     # Saml/oauth/refresh keys and
                     # auth cookie (ui1437d26);
                     # sort/public pass.
                     'saml_key', 'oauth_key',
                     'refresh_key', 'auth_cookie',
                     'backup_key', 'device_key',
                     'login_key') \
                    or re.search(r'token|secret|signature|session|'
                                 r'api[-_]?key|passw(or)?d|'
                                 r'credential|access[-_]?key|'
                                 r'private[-_]?key|auth[-_]?code|'
                                 # consumer/signing/encryption/
                                 # master key params (ui0137d26);
                                 # sort_key/partition_key pass.
                                 r'consumer[-_]?key|'
                                 r'signing[-_]?key|'
                                 r'encryption[-_]?key|'
                                 r'master[-_]?key', k):
                return 'source-secret-param'
    # Embedded credentials would be stored verbatim
    # into the embedded corpus (secret leakage), and
    # an out-of-range port is a broken provenance link
    # urlparse only rejects when .port is read.
    if parsed.username or parsed.password:
        return 'source-credentials'
    try:
        if parsed.port == 0:
            return 'source-not-url'
    except ValueError:
        return 'source-not-url'
    if not isinstance(r.get('cycle'), int) or isinstance(r.get('cycle'), bool) \
            or r['cycle'] < 0 or r['cycle'] > 1000000:
        return 'bad-cycle'
    # Punctuation-only prompts normalize to empty: no
    # trainable/searchable tokens, and every such record
    # collides on the empty dedupe key.
    if not norm(r['prompt_en']):
        return 'empty-prompt-en'
    if not norm(r['prompt_fa']):
        return 'empty-prompt-fa'
    # Swapped fa/en fields poison the cross-lingual
    # pair: every embedded record's prompt_fa carries
    # Arabic script and prompt_en carries Latin.
    if not re.search(r'[\u0621-\u064a\u066e-\u06d3]',
                     r['prompt_fa']):
        # Digits-only ('۲۰۱۶') or Arabic-comma-plus-English
        # passed the old block test with no Persian letter.
        return 'prompt-fa-not-persian'
    if not re.search(r'[A-Za-z]', r['prompt_en']):
        return 'prompt-en-not-english'
    # One Latin letter in an otherwise Persian prompt_en
    # passed the check above and poisoned the pair the
    # same way (embedded prompt_en is >=78% Latin
    # letters; prompt_fa legitimately mixes English
    # terms, so only the en side gets the majority rule).
    latin = len(re.findall(r'[A-Za-z]', r['prompt_en']))
    arabic = len(re.findall(r'[\u0600-\u06ff]', r['prompt_en']))
    if arabic > latin:
        return 'prompt-en-not-english'
    # Same for the taught text: punctuation-only
    # answer/guidance trains/searches as nothing.
    if not norm(r['answer_en']):
        return 'empty-answer'
    if not norm(r['guidance']):
        return 'empty-guidance'
    # Ids are slugs: internal whitespace/control in a
    # (trimmed) id is schema drift, not a distinct record;
    # an invisible BOM prefix or a path-like id ('../rec')
    # bypassed dedupe identity the same way.
    if not re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9._-]*',
                        r['id'].strip()):
        return 'bad-id'
    # Kind must canonicalize to a snake_case slug:
    # 'pivot!!!' routed by substring and was stored
    # verbatim as a non-canonical kind.
    if not re.fullmatch(r'[a-z0-9]+(_[a-z0-9]+)*',
                        canonical_kind(r['kind'])):
        return 'bad-kind'
    vg = r.get('version_gate')
    if vg is not None and (not isinstance(vg, str) or len(vg) > 100
            or not vg.strip()
            or any(ord(c) < 32 or 0x7f <= ord(c) <= 0x9f
                   or '\u202a' <= c <= '\u202e'
                   or '\u2066' <= c <= '\u2069'
                   or '\ud800' <= c <= '\udfff'
                   or c in '\u2028\u2029' for c in vg)):
        return 'bad-version-gate'
    return None

# Kind routing (bug-hunt 1807 resume): NO silent host-default fallthrough.
# The collector grew to ~200 kinds; the old route() sent every unmapped
# kind to word-document/powerpoint-deck/excel-formulas by host alone, so
# e.g. pivot_style, chart_type_constant and table_style records would
# have been labelled excel-formulas (label noise poisoning training).
# Now: specific kinds map to their real skill by the explicit rules
# below, genuinely generic kinds are listed in GENERIC_KINDS (host skill
# is their correct label, as in the already-bundled records), and any
# other kind returns None so the caller skips and counts it fail-closed.
HOST_SKILL = {'Excel': 'excel-formulas', 'Word': 'word-document',
              'PowerPoint': 'powerpoint-deck'}
GENERIC_KINDS = {
    'vba_object', 'vba_member', 'ribbon_idmso', 'shortcut', 'field_code',
    'openxml_part', 'file_format', 'file_format_constant',
    'save_as_file_type', 'save_format_constant', 'save_options',
    'builtin_property', 'view_type', 'window_state', 'goto_item',
    'reference_kind', 'reference_type', 'unit_constant', 'tri_state',
    'direction', 'media_type', 'html_version', 'wba_template',
    'mouse_pointer', 'align_command', 'zorder_command', 'paste_type',
    'paste_data_type', 'paste_special_operation', 'insert_shift_direction',
    'delete_shift_direction', 'insert_format_origin', 'alert_level',
    'arrange_style', 'print_handout_order', 'find_look_in', 'find_wrap',
    'find_look_at', 'replace_mode', 'search_order', 'search_direction',
    'enable_selection', 'enable_cancel_key', 'display_blanks_as',
    'calculation_mode', 'calculation_state', 'corrupt_load',
    'update_links', 'update_option', 'sheet_type', 'sheet_visibility',
    'reference_style', 'file_access', 'cell_type', 'goto_item',
    'header_guess', 'header_footer_index', 'auto_size', 'story_type',
    'break_type', 'section_start', 'protection_type', 'sort_order',
    'sort_on', 'sort_data_option', 'sort_orientation', 'sort_method',
    'sort_asc_desc', 'autofilter_operator', 'format_condition_operator',
    'data_validation_type', 'data_validation_option', 'cell_vertical_alignment',
    'vertical_alignment', 'vertical_anchor', 'horizontal_alignment',
    'paragraph_alignment', 'ppt_paragraph_alignment',
    'mso_paragraph_alignment', 'text_orientation', 'text_direction',
    'text_level_effect', 'anim_text_unit_effect', 'far_east_line_break_level',
    'text_platform', 'character_case', 'change_case', 'word_view_type',
    'revision_info', 'drop_position', 'tab_alignment', 'tab_leader',
    'line_spacing_rule', 'row_height_rule', 'page_orientation',
    'page_vertical_alignment', 'paper_size', 'slide_size_type',
    'placeholder_type', 'building_block_type', 'content_control_type',
    'list_number_style', 'numbered_bullet_style', 'bullet_type',
    'page_number_style', 'table_direction', 'caption_position',
    'link_type', 'text_style_type', 'style_type', 'theme_font_slot',
    'theme_font_token', 'selection_type', 'publish_source_type',
    'movement_type', 'collapse_direction', 'wrap_type', 'tab_stop_type',
    'indent_control', 'location_in_table', 'worksheet_function',
}
# Ordered (substrings, skill): first match wins. PPT shape/style kinds
# are presentation design; the same concepts in Excel/Word are styles.
KIND_RULES = [
    (('pivot', 'slicer', 'timeline_style', 'consolidation', 'dax'),
     'pivot-analysis'),
    (('chart', 'axis', 'trendline', 'data_label', 'error_bar', 'legend',
      'statistic'), 'chart-storytelling'),
    (('smartart',), 'infographic-slides'),
    (('anim', 'transition', 'slideshow', 'slide_layout', 'entry_effect',
      'after_effect'), 'presentation-design'),
    (('table_style', 'table_format', 'table_style_element'), 'table-styles'),
    (('conditional_formatting',), 'conditional-formatting'),
    (('data_validation',), 'data-validation'),
    (('number_format', 'datetime_format'), 'styles-formatting'),
    (('powerquery',), 'power-query-cleaning'),
    (('error_value',), 'error-diagnosis'),
    (('content_control',), 'form-design-word'),
    (('section_break',), 'long-document'),
    (('autoshape', 'shape_type', 'connector', 'arrowhead', 'callout',
      'flip_command'), 'infographic-slides'),
    (('print_output', 'print_range'), 'print-setup'),
    (('action_type', 'black_white_mode', 'sound_', 'text_unit_effect',
      'advance_mode', 'mouse_activation'), 'presentation-design'),
    (('tick_mark',), 'chart-storytelling'),
]
# Trainer 2026-12-26 10:37 Kabul: collector to 16352; 1811 records
# skipped unknown-kind. Root cause: requirement-set suffixes
# (_api119/_desktop14/_online11/_121) made the same object family a
# new kind every cycle, so the explicit dict always lagged. Fix at
# the root: strip the version suffix before lookup (463 records then
# hit existing explicit routes), and route the remaining genuinely
# new object families by precedent below instead of ~180 one-off
# dict entries that the next version suffix would orphan again.
# Ordered, first match wins; specific families precede generic ones
# (table-of-contents before table, page-setup before word page).
FAMILY_RULES = [
    # Trainer 2026-12-27 00:07 Kabul (collector 18964): 500 new
    # Office/PowerPoint records skipped unknown-kind. Project task/
    # resource field constants follow projectprojectfields_js ->
    # backup-recovery; Office EventType follows office_event_type_js
    # -> backup-recovery; PowerPoint ErrorCodes follows
    # error_codes_js -> error-diagnosis. OneNote/Visio (1258) stay
    # unknown-app fail-closed: not OMNIX hosts.
    (('projecttaskfields', 'projectresourcefields',
      'office_eventtype'), 'backup-recovery'),
    (('errorcodes',), 'error-diagnosis'),
    # Trainer 2026-12-26 17:37 Kabul (collector snapshot 17632):
    # preview/mailbox requirement sets + ExcelApi 12-19 event-args and
    # cell-value families, routed by existing precedent, specific
    # first (sensitivity/protection before generic document, error
    # cell values before image cell values, table/worksheet event
    # args before generic worksheetchange). OneNote/Visio records
    # stay unknown-app fail-closed: not OMNIX hosts.
    (('sensitivitylabel',), 'workbook-protection'),
    (('cellpropertiesprotection', 'formatprotection'),
     'workbook-protection'),
    (('documentprotectoptions', 'documentcheckin',
      'documentendreview', 'documentreplywithchanges',
      'documentsendforreview', 'documentmergeoptions',
      'commentdetail', 'word_commenteventargs'),
     'track-changes-review'),
    (('documentprintout', 'pagelayout'), 'print-setup'),
    (('documentexportasfixedformat', 'documentsendfax',
      'settingschangedeventargs', 'workbookautosavesetting'),
     'backup-recovery'),
    (('gotooptions',), 'long-document'),
    (('removeduplicates',), 'duplicate-detection'),
    (('searchcriteria', 'replacecriteria', 'excel_filter'),
     'data-cleaning'),
    (('iconcollection', 'excel_icon_js'), 'conditional-formatting'),
    (('errorcellvalue', 'externalcodeserviceobjectcellvalue'),
     'error-diagnosis'),
    (('localimagecellvalue', 'base64encodedimage',
      'excel_shapeactivated', 'excel_shapedeactivated'),
     'dashboard-design'),
    (('dataconnection',), 'external-links'),
    (('excel_tablechangedeventargs', 'excel_tableaddedeventargs',
      'excel_tabledeletedeventargs',
      'excel_tableselectionchangedeventargs', 'excel_binding',
      'rangeviewcollection', 'rangereference'), 'excel-database'),
    (('worksheetformatchange', 'cellproperties',
      'columnproperties', 'rowproperties',
      'settablecolumnproperties', 'settablerowproperties'),
     'styles-formatting'),
    (('excel_worksheetactivated', 'excel_worksheetadded',
      'excel_worksheetdeactivated', 'excel_worksheetdeleted',
      'excel_worksheetselectionchange', 'excel_selectionchange',
      'excel_functionresult', 'excel_requestcontext'),
     'excel-formulas'),
    (('powerpoint_shape', 'powerpoint_graphic',
      'pictureaddoptions', 'geometricshape'), 'infographic-slides'),
    (('powerpoint_presentation', 'slideselectionchange'),
     'powerpoint-deck'),
    (('documentcountnumbereditems', 'documentrangeoptions'),
     'word-document'),
    # Outlook mailbox requirement sets: same app-state family as
    # mailbox_js/mailboxenums_* (backup-recovery, no Outlook skill).
    (('loadedmessagecompose', 'decryptedmessage',
      'messagedecrypt', 'spamreporting', 'appointmentcompose',
      'displayedbody', 'displayedsubject', 'isalldayevent',
      'accesscontrols', 'initializationcontextchange',
      'replyformattachment', 'mailboxevent', 'mailboxenums',
      'office_mailbox_js'), 'backup-recovery'),
    (('contentcontrol', 'repeatingsectionitem'), 'form-design-word'),
    (('customxml', 'xmlnode', 'xmlmapping', 'xmlsetmapping',
      'htmldivision', 'selectnodesoptions',
      'selectsinglenodeoptions', 'changedirectionstate'),
     'data-cleaning'),
    (('tableofcontents', 'tableoffigures', 'tableofauthorities',
      'bibliography', 'word_index', 'word_field'), 'long-document'),
    (('pagesetup',), 'print-setup'),
    (('headerfooter',), 'headers-footers'),
    (('alloweditrange', 'worksheetprotection'), 'workbook-protection'),
    (('nameditem',), 'named-ranges'),
    (('subtotals', 'showasrule'), 'pivot-analysis'),
    (('formulachange',), 'formula-audit'),
    (('linkedentity', 'cardlayout', 'entitycard', 'entitycompact',
      'entityview', 'entityproperty', 'cellcontrol',
      'settablecellproperties', 'basiccardlayout', 'basiccompactlayout',
      'basicviewlayouts', 'excel_tablescopedcollection',
      'insertworksheet'), 'excel-database'),
    (('excel_window', 'excel_pane', 'excel_image',
      'groupshapecollection'), 'dashboard-design'),
    (('worksheetmove', 'worksheetnamechange',
      'worksheetvisibilitychange', 'worksheetrowhiddenchange',
      'worksheetchange', 'worksheetcalculated', 'workbookactivated',
      'changedeventdetail', 'excel_runtime', 'runoptions',
      'customfunction', 'checkspelling'), 'excel-formulas'),
    (('revision', 'reviewer', 'word_editor', 'coauthor', 'conflict',
      'documentcompare'), 'track-changes-review'),
    (('hyperlink', 'linkformat', 'oleformat', 'word_source'),
     'external-links'),
    (('word_tablecolumn', 'word_tablerow', 'word_tablesort',
      'word_tableautoformat', 'word_tablecell', 'word_tableconvert'),
     'table-styles'),
    (('word_list', 'linenumbering'), 'styles-formatting'),
    (('word_shape', 'insertshape', 'word_textframe', 'word_canvas',
      'word_frame', 'threedimensional', 'glowformat', 'word_shading',
      'dropcap', 'tabstop', 'lineformat', 'textcolumn',
      'rangetextrun'),
     'styles-formatting'),
    (('word_selection', 'word_view', 'word_window', 'word_pane',
      'word_page', 'word_application', 'word_template',
      'buildingblock', 'bookmark', 'word_break', 'websettings',
      'documentlibraryversion', 'word_rangescopedcollection'),
     'word-document'),
]
def base_kind(k):
    """Kind without its requirement-set version suffix.

    Trainer 2026-12-26 17:37 Kabul: collector to 17560 added
    _preview_js (Word/Excel/PowerPoint preview APIs) and
    _mailbox115/_mailbox116_js (Outlook requirement sets) suffixes;
    same root cause as _apiNN -- strip them too so existing explicit
    routes (word_document_js, mailbox_js families) hit instead of
    orphaning ~500 records as unknown-kind every cycle."""
    k = re.sub(r'_(api|desktop|online|mailbox)\d+(?=_js$)', '', k)
    k = re.sub(r'_preview(?=_js$)', '', k)
    return re.sub(r'_\d+(?=_js$)', '', k)
def route(r):
    """(skill, tool) or None for an unmapped kind (skip, never guess)."""
    k = canonical_kind(r['kind'])
    app = APPS[r['app'].strip().casefold()]
    bk = base_kind(k)
    if k == 'language_id' and app == 'Word':
        # wdLanguageID* proofing/locale (country_setting precedent);
        # the kind-level powerpoint-deck route is for mso* constants.
        s = 'word-document'
    elif k == 'selection_mode_js' and app == 'any':
        # Office common-API SelectionMode gates selected-data
        # retrieval (coercion_type_js family -> data-cleaning);
        # Word SelectionMode is cursor selection, stays word-document
        # via the kind-level route. Host-split, not one label for both.
        s = 'data-cleaning'
    elif k in skill:
        s = skill[k]
    elif bk in skill:
        s = skill[bk]
    elif k in GENERIC_KINDS:
        # Generic kinds are host-labelled; a cross-host ('any')
        # generic kind has no truthful host skill, fail closed.
        s = HOST_SKILL.get(app)
        if s is None:
            return None
    else:
        s = None
        # Family/kind needles match as substrings of the
        # base kind (trainer-authoritative routing: the
        # needles are concatenated API tokens, e.g.
        # 'chart' in 'excel_chartseries_js' and
        # 'contentcontrol' in
        # 'word_datepickercontentcontrol_js'; pure
        # Token-boundary matching orphaned 1,442 corpus
        # records as unknown-kind). The UI lane's
        # false-friend tokens are excluded first, with
        # Both token boundaries honoured for them: plain
        # substring routed 'legendary_style' and
        # 'my_legendary_style' to chart ('legend') and
        # 'chartreuse_color' / 'x_chartreuse_color' to
        # chart, label noise.
        searchable = '_'.join(
            tok for tok in bk.split('_')
            if tok not in ('legendary', 'chartreuse'))
        def hit(n):
            return n in searchable
        for needles, mapped in FAMILY_RULES + KIND_RULES:
            if any(hit(n) for n in needles):
                s = mapped
                break
        if s is None and any(hit(n) for n in (
                'style', 'theme', 'color', 'font', 'border', 'line_',
                'fill', 'shadow', 'reflection', 'bevel', 'preset',
                'texture', 'gradient', 'material', 'interior', 'pattern',
                'underline', 'cell_style', 'builtin_style')):
            s = 'presentation-design' if app == 'PowerPoint' \
                else 'styles-formatting'
        if s is None:
            return None
    tool = 'show_office_tool' if k == 'ribbon_idmso' else 'search_office_reference'
    return s, tool

def _unencodable(value):
    # A lone surrogate (or U+2028/29) in an EXISTING record
    # passed the id check, then crashed the atomic write's
    # UTF-8 encode with a traceback -- the source-side
    # validate() rejects these, the existing side did not.
    if isinstance(value, str):
        return any('\ud800' <= c <= '\udfff'
                   or c in '\u2028\u2029' for c in value)
    if isinstance(value, dict):
        return any(_unencodable(k) or _unencodable(v)
                   for k, v in value.items())
    if isinstance(value, list):
        return any(_unencodable(v) for v in value)
    return False

def _too_deep(value, cap=100):
    # Iterative depth check: a deeply nested existing
    # record crashed _unencodable (and would crash the
    # write's json.dumps) with a RecursionError
    # traceback instead of failing closed clean.
    stack = [(value, 0)]
    while stack:
        node, depth = stack.pop()
        if depth > cap:
            return True
        if isinstance(node, dict):
            stack.extend((v, depth + 1) for v in node.values())
        elif isinstance(node, list):
            stack.extend((v, depth + 1) for v in node)
    return False

def _no_dup_keys(pairs):
    obj = {}
    for key, value in pairs:
        if key in obj:
            # Duplicate JSON keys silently last-won:
            # validation never saw the first id/cycle,
            # and first-wins parsers downstream disagree.
            raise ValueError(f'duplicate key: {key}')
        obj[key] = value
    return obj

def _lines(path):
    # utf-8-sig: a BOM made the first existing record
    # crash json.loads (and silently ate the first
    # source record as bad-json). Split on '\n' only:
    # splitlines() also splits U+2028/U+2029/U+0085,
    # tearing a record that carries one in half.
    return path.read_text(encoding='utf-8-sig').split('\n')

def main():
    # source == target rewrote the collector corpus in
    # embedded format (and every record dup-skipped
    # against itself): refuse the same file, by path
    # or by inode (hardlink).
    try:
        same = source.resolve() == target.resolve() or (
            source.exists() and target.exists()
            and os.path.samefile(source, target))
    except OSError:
        same = False
    if same:
        print('error: source and target are the same file',
              file=sys.stderr)
        return 1
    existing = []
    try:
        target_lines = _lines(target)
        source_lines = _lines(source)
    except (OSError, UnicodeDecodeError) as exc:
        print(f'error: cannot read corpus: {exc}', file=sys.stderr)
        return 1
    for line in target_lines:
        if not line.strip():
            continue
        try:
            record = json.loads(line,
                                object_pairs_hook=_no_dup_keys)
        except RecursionError:
            print('error: corrupt existing corpus: '
                  'too deeply nested', file=sys.stderr)
            return 1
        except ValueError as exc:
            # Corrupt existing corpus fails closed with a
            # clean error and no write, not a traceback.
            print(f'error: corrupt existing corpus: {exc}',
                  file=sys.stderr)
            return 1
        if not isinstance(record, dict) \
                or not isinstance(record.get('id'), str):
            print('error: corrupt existing corpus: '
                  'record without a string id', file=sys.stderr)
            return 1
        if _too_deep(record):
            print('error: corrupt existing corpus: '
                  'too deeply nested', file=sys.stderr)
            return 1
        if _unencodable(record):
            print('error: corrupt existing corpus: unencodable '
                  'character (lone surrogate or U+2028/29)',
                  file=sys.stderr)
            return 1
        existing.append(record)
    ids = set()
    for r in existing:
        eid = r['id'].strip()
        if eid in ids:
            print(f'error: duplicate id in existing corpus: {r.get("id")}',
                  file=sys.stderr)
            return 1
        ids.add(eid)
    # prompt -> kinds already carrying it: disambiguation
    # below is only for a genuinely distinct kind.
    prompts_en = {}
    prompts_fa = {}
    for r in existing:
        prompts_en.setdefault(norm(r.get('prompt_en')),
                              set()).add(canonical_kind(r.get('kind')))
        prompts_fa.setdefault(norm(r.get('prompt_fa')),
                              set()).add(canonical_kind(r.get('kind')))
    added = skipped_dup = skipped_invalid = 0
    reasons = {}
    for line in source_lines:
        if not line.strip():
            continue
        if len(line) > 65536:
            skipped_invalid += 1
            reasons['oversized-line'] = reasons.get('oversized-line', 0) + 1
            continue
        try:
            r = json.loads(line, object_pairs_hook=_no_dup_keys)
        except (ValueError, RecursionError):
            skipped_invalid += 1
            reasons['bad-json'] = reasons.get('bad-json', 0) + 1
            continue
        problem = validate(r)
        if problem:
            skipped_invalid += 1
            reasons[problem] = reasons.get(problem, 0) + 1
            continue
        r = dict(r)
        # Trim before dedupe/store: a padded id
        # (' rec-1 ') bypassed duplicate detection and
        # stored a second copy of the same record.
        r['id'] = r['id'].strip()
        if r['id'] in ids:
            skipped_dup += 1
            continue
        r['kind'] = canonical_kind(r['kind'])
        r['source'] = re.sub(
            r'^(https?)://',
            lambda m: m.group(1).casefold() + '://',
            r['source'].strip(), flags=re.IGNORECASE)
        if norm(r['prompt_en']) in prompts_en:
            # Same name, distinct kind: disambiguate. A
            # same-kind duplicate is just a duplicate --
            # it used to slip through once with the suffix.
            if r['kind'] in prompts_en[norm(r['prompt_en'])]:
                skipped_dup += 1
                continue
            # Only strip a trailing '?' that is actually
            # there (the old code chopped the last
            # character whatever it was).
            base = r['prompt_en'].rstrip()
            if base.endswith('?'):
                base = base[:-1].rstrip()
            r['prompt_en'] = f"{base} (as {r['kind'].replace('_', ' ')})?"
            # The suffix must not push the stored prompt
            # past the cap validation just enforced.
            if len(r['prompt_en']) > REQUIRED['prompt_en'] \
                    or norm(r['prompt_en']) in prompts_en:
                skipped_dup += 1
                continue
        if norm(r['prompt_fa']) in prompts_fa:
            if r['kind'] in prompts_fa[norm(r['prompt_fa'])]:
                skipped_dup += 1
                continue
            r['prompt_fa'] = r['prompt_fa'] + f" ({r['kind']})"
            if len(r['prompt_fa']) > REQUIRED['prompt_fa'] \
                    or norm(r['prompt_fa']) in prompts_fa:
                skipped_dup += 1
                continue
        routed = route(r)
        if routed is None:  # unmapped kind: fail closed, never host-guess
            skipped_invalid += 1
            reasons['unknown-kind:' + r['kind']] = \
                reasons.get('unknown-kind:' + r['kind'], 0) + 1
            continue
        s, t = routed
        existing.append({'answer': r['answer_en'], 'category': r['category'],
          'cycle': r['cycle'], 'example': None, 'expected_skill': s,
          'expected_tool': t, 'guidance': r['guidance'],
          'host': APPS[r['app'].strip().casefold()], 'id': r['id'],
          'kind': r['kind'], 'license_note': r['license_note'],
          'name': r['name'], 'prompt_en': r['prompt_en'],
          'prompt_fa': r['prompt_fa'], 'source': r['source'],
          'version_gate': r.get('version_gate')})
        ids.add(r['id'])
        prompts_en.setdefault(norm(r['prompt_en']),
                              set()).add(r['kind'])
        prompts_fa.setdefault(norm(r['prompt_fa']),
                              set()).add(r['kind'])
        added += 1
    # mkstemp O_EXCL in the target dir: the predictable
    # '<target>.tmp' path followed a pre-planted symlink
    # and truncated its victim before replacing. Preserve
    # the target mode; fsync before the replace.
    fd, tmp_name = tempfile.mkstemp(
        dir=str(target.parent), prefix=target.name + '.',
        suffix='.tmp')
    try:
        with os.fdopen(fd, 'w', encoding='utf-8') as fh:
            fh.write(''.join(
                json.dumps(r, ensure_ascii=False, sort_keys=True)
                + '\n' for r in existing))
            fh.flush()
            os.fsync(fh.fileno())
        try:
            os.chmod(tmp_name,
                     stat.S_IMODE(target.stat().st_mode))
        except OSError:
            pass
        os.replace(tmp_name, target)
    except BaseException:
        try:
            os.unlink(tmp_name)
        except OSError:
            pass
        raise
    print(f'added={added} skipped_dup={skipped_dup} '
          f'skipped_invalid={skipped_invalid} total={len(existing)} '
          f'bytes={target.stat().st_size} reasons={reasons}')
    return 0

if __name__ == '__main__':
    sys.exit(main())
