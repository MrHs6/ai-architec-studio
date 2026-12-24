require 'sketchup.rb'
require 'fileutils'
require 'json'
require 'securerandom'

module ArchiTecStudio
  def self.model_context(model)
    path = model.path
    title = [model.title, (File.basename(path) unless path.empty?), 'Untitled'].find { |item| item && !item.empty? }
    page = model.pages.selected_page
    view = page ? page.name : (model.active_view.camera.perspective? ? 'Perspective' : 'Orthographic')
    { document: title, file: path, view: view }
  end

  def self.entity_id(entity)
    entity.respond_to?(:persistent_id) ? entity.persistent_id : entity.entityID
  end

  def self.bounds_dimensions(bounds)
    return nil unless bounds.valid?
    [bounds.width, bounds.height, bounds.depth].map(&:to_f)
  end

  def self.describe_model(model, doc)
    selection = model.selection
    entities = selection.empty? ? model.entities : selection
    samples = entities.take(24).map do |entity|
      # Some third-party entities cannot calculate a volume. Preserve the rest of the selection.
      volume = begin
        entity.respond_to?(:volume) ? entity.volume.to_f : nil
      rescue StandardError
        nil
      end
      { id: entity_id(entity), type: entity.typename,
        name: entity.respond_to?(:name) ? entity.name : nil,
        bounds_xyz_inches: entity.respond_to?(:bounds) ? bounds_dimensions(entity.bounds) : nil,
        solid_volume_cubic_inches: volume && volume > 0 ? volume : nil }
    end
    model_context(model).merge(
      document_id: doc, process_id: Process.pid, version: Sketchup.version,
      edition: (2000 + Sketchup.version.to_i).to_s, units: 'inches',
      selected: selection.take(100).map { |entity| entity_id(entity) },
      analysis: { top_level_entity_count: model.entities.size, selection_count: selection.size,
                  model_bounds_xyz_inches: bounds_dimensions(model.bounds),
                  sample_scope: selection.empty? ? 'top-level entities' : 'selection',
                  sample_truncated: entities.size > samples.size, samples: samples }
    )
  end

  def self.execute(req)
    model = Sketchup.active_model
    raise 'Open or select a SketchUp model first.' unless model
    doc = "#{Process.pid}:#{model.object_id}:#{model.path}"
    args = req.fetch('args')
    command = req.fetch('command')
    return describe_model(model, doc) if command == 'get_context'
    raise 'The active SketchUp model changed. Inspect the new tab before editing or exporting.' unless args['document_id'] == doc
    if %w[save_copy export_obj render_png].include?(command)
      uuid = args.fetch('request_id')
      raise 'Invalid request ID' unless /\A[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\z/i =~ uuid
      key = [doc, uuid, command]
      return @receipts[key] if @receipts.key?(key)
      folder = File.join(ENV.fetch('LOCALAPPDATA'),'AIArchiTec','Exports',uuid)
      FileUtils.mkdir_p(folder)
      path = File.join(folder,{'save_copy'=>'model.skp','export_obj'=>'model.obj','render_png'=>'view.png'}.fetch(command))
      raise 'Output already exists' if File.exist?(path)
      ok = case command
           when 'save_copy' then model.save_copy(path)
           when 'export_obj' then model.export(path,false)
           else model.active_view.write_image(path)
           end
      raise 'Host could not write the output' unless ok && File.size?(path)
      return @receipts[key] = {path: path, bytes: File.size(path)}
    end
    raise 'Unsupported SketchUp command' unless command == 'create_mesh'
    uuid = args.fetch('request_id')
    raise 'Invalid request ID' unless /\A[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\z/i =~ uuid
    key = [doc,uuid.downcase]
    return @receipts[key] if @receipts.key?(key)
    verts = args.fetch('vertices')
    faces = args.fetch('faces')
    raise 'Invalid mesh' unless (3..20000).cover?(verts.size) && (1..30000).cover?(faces.size)
    points = verts.map do |v|
      raise 'Invalid vertex' unless v.size == 3 && v.all?{|x| x.is_a?(Numeric) && x.abs < 1e9}
      Geom::Point3d.new(*v)
    end
    model.start_operation('AI Archi-Tec · Mesh', true)
    begin
      group = model.entities.add_group
      group.name = args.fetch('name').to_s[0,120]
      faces.each do |f|
        raise 'Invalid triangle' unless f.size == 3 && f.uniq.size == 3 && f.all?{|i| i.is_a?(Integer) && i.between?(0,points.size-1)}
        raise 'Degenerate triangle' unless group.entities.add_face(f.map{|i| points[i]})
      end
      result = {created: group.name,id: entity_id(group),triangles: faces.size}
      model.commit_operation
      @receipts[key] = result
    rescue StandardError
      model.abort_operation
      raise
    end
  end
  UI.stop_timer(@timer) if @timer
  @receipts = {}
  base = File.join(ENV.fetch('LOCALAPPDATA'), 'AIArchiTec')
  root = File.join(base, 'Sessions', 'SketchUp', Process.pid.to_s)
  FileUtils.mkdir_p(root)
  edition = (2000 + Sketchup.version.to_i).to_s
  File.write(File.join(root, 'host.json'), JSON.generate({ pid: Process.pid, version: edition }))
  status_dir = File.join(base, 'HostContext', 'SketchUp')
  status_file = File.join(status_dir, "#{Process.pid}.json")
  previous_status = nil
  @timer = UI.start_timer(0.35,true) do
    FileUtils.touch(File.join(root,'heartbeat'))
    begin
      model = Sketchup.active_model
      snapshot = JSON.generate({ schema: 1, pid: Process.pid, edition: edition }.merge(model ? model_context(model) : {}))
      if snapshot != previous_status
        FileUtils.mkdir_p(status_dir)
        File.binwrite(status_file + '.tmp', snapshot)
        File.rename(status_file + '.tmp', status_file)
        previous_status = snapshot
      end
    rescue StandardError
      # The context strip must not interrupt request handling.
    end

    # Windows backslashes in LOCALAPPDATA are glob escapes. Enumerate the directory literally.
    Dir.entries(root).select { |name| /\A[0-9a-f]{32}\.req\z/i =~ name }.first(4).each do |name|
      path = File.join(root, name)
      output = path.sub(/\.req\z/, '.out')
      working = path.sub(/\.req\z/, '.working')
      begin
        File.rename(path, working)
      rescue SystemCallError
        next
      end
      begin
        req = JSON.parse(File.binread(working).force_encoding('UTF-8').sub(/\A\uFEFF/,''))
        raise 'Expired request' if req.fetch('expires') < Time.now.to_i
        result = execute(req)
      rescue StandardError => e
        result = {error: e.message}
      end
      pending = path.sub(/\.req\z/,'.pending')
      begin
        File.binwrite(pending, JSON.generate(result))
        File.rename(pending, output)
      ensure
        FileUtils.rm_f(working)
      end
    end
  rescue StandardError => e
    warn "Studio connector: #{e.message}"
  end
end
