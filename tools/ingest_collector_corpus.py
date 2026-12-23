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
import json, os, pathlib, re, sys, unicodedata

root = pathlib.Path(__file__).resolve().parents[1]
target = pathlib.Path(sys.argv[2]).expanduser() if len(sys.argv) > 2 \
    else root / 'knowledge/excel-training-corpus.jsonl'
source = pathlib.Path(sys.argv[1] if len(sys.argv) > 1
    else '~/workspace/omnix-data-collector/corpus/office-training-corpus.jsonl').expanduser()

skill = {
 'powerquery_function':'power-query-cleaning','powerquery_category':'power-query-cleaning',
 'dax_function':'pivot-analysis','dax_category':'pivot-analysis',
 'error_value':'error-diagnosis','conditional_formatting':'conditional-formatting',
 'conditional_formatting_rule_type':'conditional-formatting','data_validation_type':'data-validation',
 'data_validation_option':'data-validation','pivot_summarize_by':'pivot-analysis',
 'pivot_show_values_as':'pivot-analysis','chart_type':'chart-storytelling','chart_subtype':'chart-storytelling',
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
 'tick_label_orientation':'chart-storytelling'}

APPS = {'excel': 'Excel', 'word': 'Word', 'powerpoint': 'PowerPoint'}
REQUIRED = {  # field -> max chars
    'id': 200, 'kind': 100, 'name': 200, 'category': 200,
    'prompt_en': 1000, 'prompt_fa': 1000, 'answer_en': 4000,
    'guidance': 4000, 'source': 1000, 'license_note': 500}

def norm(text):
    """Normalized prompt key: fold Arabic-script variants, ZWNJ,
    diacritics, case and punctuation so near-duplicates collide."""
    t = unicodedata.normalize('NFKC', str(text or ''))
    t = (t.replace('ي', 'ی').replace('ى', 'ی').replace('ك', 'ک')
          .replace('ة', 'ه').replace('‌', ' '))
    t = ''.join(c for c in t
                if not ('ً' <= c <= 'ٟ' or c in 'ٰـ'))
    return ' '.join(re.findall(r'[^\W_]+', t.casefold(), flags=re.UNICODE))

def validate(r):
    if not isinstance(r, dict):
        return 'not-an-object'
    for field, cap in REQUIRED.items():
        v = r.get(field)
        if not isinstance(v, str) or not v.strip():
            return f'missing-{field}'
        if len(v) > cap:
            return f'oversized-{field}'
    if str(r.get('app', '')).strip().casefold() not in APPS:
        return 'unknown-app'
    if not r['source'].startswith(('https://', 'http://')):
        return 'source-not-url'
    if not isinstance(r.get('cycle'), int) or isinstance(r.get('cycle'), bool) \
            or r['cycle'] < 0:
        return 'bad-cycle'
    vg = r.get('version_gate')
    if vg is not None and not isinstance(vg, str):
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
def route(r):
    """(skill, tool) or None for an unmapped kind (skip, never guess)."""
    k = r['kind']; app = APPS[r['app'].strip().casefold()]
    if k in skill:
        s = skill[k]
    elif k in GENERIC_KINDS:
        s = HOST_SKILL[app]
    else:
        s = None
        for needles, mapped in KIND_RULES:
            if any(n in k for n in needles):
                s = mapped
                break
        if s is None and any(n in k for n in (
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

def main():
    existing = []
    for line in target.read_text(encoding='utf-8').splitlines():
        if line.strip():
            existing.append(json.loads(line))
    ids = set()
    for r in existing:
        if r.get('id') in ids:
            print(f'error: duplicate id in existing corpus: {r.get("id")}',
                  file=sys.stderr)
            return 1
        ids.add(r.get('id'))
    prompts_en = {norm(r.get('prompt_en')) for r in existing}
    prompts_fa = {norm(r.get('prompt_fa')) for r in existing}
    added = skipped_dup = skipped_invalid = 0
    reasons = {}
    for line in source.read_text(encoding='utf-8').splitlines():
        if not line.strip():
            continue
        if len(line) > 65536:
            skipped_invalid += 1
            reasons['oversized-line'] = reasons.get('oversized-line', 0) + 1
            continue
        try:
            r = json.loads(line)
        except ValueError:
            skipped_invalid += 1
            reasons['bad-json'] = reasons.get('bad-json', 0) + 1
            continue
        problem = validate(r)
        if problem:
            skipped_invalid += 1
            reasons[problem] = reasons.get(problem, 0) + 1
            continue
        if r['id'] in ids:
            skipped_dup += 1
            continue
        r = dict(r)
        if norm(r['prompt_en']) in prompts_en:
            # Same name, distinct kind: disambiguate. Only strip a
            # trailing '?' that is actually there (the old code chopped
            # the last character whatever it was).
            base = r['prompt_en'].rstrip()
            if base.endswith('?'):
                base = base[:-1].rstrip()
            r['prompt_en'] = f"{base} (as {r['kind'].replace('_', ' ')})?"
            if norm(r['prompt_en']) in prompts_en:
                skipped_dup += 1
                continue
        if norm(r['prompt_fa']) in prompts_fa:
            r['prompt_fa'] = r['prompt_fa'] + f" ({r['kind']})"
            if norm(r['prompt_fa']) in prompts_fa:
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
        prompts_en.add(norm(r['prompt_en']))
        prompts_fa.add(norm(r['prompt_fa']))
        added += 1
    tmp = target.with_suffix(target.suffix + '.tmp')
    tmp.write_text(''.join(json.dumps(r, ensure_ascii=False, sort_keys=True) + '\n'
                           for r in existing), encoding='utf-8')
    os.replace(tmp, target)
    print(f'added={added} skipped_dup={skipped_dup} '
          f'skipped_invalid={skipped_invalid} total={len(existing)} '
          f'bytes={target.stat().st_size} reasons={reasons}')
    return 0

if __name__ == '__main__':
    sys.exit(main())
